"""Opt-in hardware acceptance test for one new Agent Access Hub pair (Python 3.11+)."""
import argparse
from concurrent.futures import ThreadPoolExecutor
from contextlib import closing
import hashlib
import http.client
import json
import os
from pathlib import Path
import re
import struct
import subprocess
import sys
import threading
import time
import uuid


def check(ok, reason):
    if not ok:
        raise RuntimeError(reason)


def log(*parts):
    print(time.strftime("%H:%M:%S"), *parts, flush=True)


def idle(*counts):
    return all(type(value) is int and value == 0 for value in counts)


def api(port, path, body=None, expected=200):
    with closing(http.client.HTTPConnection("127.0.0.1", port, timeout=90)) as conn:
        conn.request("GET" if body is None else "POST", path,
                     None if body is None else json.dumps(body), {"Content-Type": "application/json"})
        reply = conn.getresponse()
        # A rejected duplicate should be a 409. If an engine accidentally
        # accepted it, let its response finish before reporting the failure.
        data = reply.read()
        check(reply.status == expected, f"{path} returned HTTP {reply.status}, expected {expected}")
        if expected == 200:
            return json.loads(data)


def graph(upscaler, prefix, color):
    return {"prompt": {
        "1": {"class_type": "EmptyImage", "inputs": {"width": 512, "height": 512, "batch_size": 1, "color": color}},
        "2": {"class_type": "UpscaleModelLoader", "inputs": {"model_name": upscaler}},
        "3": {"class_type": "ImageUpscaleWithModel", "inputs": {"image": ["1", 0], "upscale_model": ["2", 0]}},
        "4": {"class_type": "SaveImage", "inputs": {"images": ["3", 0], "filename_prefix": prefix}},
    }}


def stream(port, body, started):
    with closing(http.client.HTTPConnection("127.0.0.1", port, timeout=300)) as conn:
        conn.request("POST", "/v1/chat/completions", json.dumps(body), {"Content-Type": "application/json"})
        reply = conn.getresponse()
        check(reply.status == 200 and reply.headers.get_content_type() == "text/event-stream",
              f"Strata SSE unavailable (HTTP {reply.status})")
        content = []
        for line in reply:
            if not line.startswith(b"data:"):
                continue
            data = line[5:].strip()
            if data == b"[DONE]":
                text = "".join(content).strip()
                check(text, "SSE ended without answer text")
                return len(text)
            event = json.loads(data)
            check("error" not in event, "Strata SSE reported an error")
            if event.get("choices"):
                delta = event["choices"][0]["delta"]
                content.append(delta.get("content") or "")
                started.set()
    raise RuntimeError("SSE ended without [DONE]")


class Trial:
    def __init__(self, args):
        self.hub = args.hub.resolve(strict=True)
        check(self.hub.name.lower() == "hubcoord.exe" and self.hub.is_file(), "expected HubCoord.exe")
        self.profile = args.profile
        self.upscaler = args.upscaler
        self.env = os.environ.copy()
        check("AGENTHUB_EXPECT_GENERATION" not in self.env, "refusing an inherited generation")
        self.generation = None
        self.ports = None
        self.instances = Path(self.env["LOCALAPPDATA"]) / "AgentAccessHub" / "coordination" / "instances"
        # Portable layout: app/tools/Coordination/HubCoord.exe beside a root runtime/.
        app = self.hub.parent.parent.parent
        runtime = app.parent / "runtime"
        if app.name.lower() == "app" and (runtime / "host" / "fxr").is_dir():
            self.env.update(DOTNET_ROOT=str(runtime), DOTNET_ROOT_X64=str(runtime), DOTNET_MULTILEVEL_LOOKUP="0")

    def cli(self, *args, allow_offline=False):
        proc = subprocess.run([str(self.hub), *args], cwd=self.hub.parent, env=self.env,
                              capture_output=True, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        report = json.loads(proc.stdout)
        check(proc.returncode == 0 and (args[0] == "plan" or report.get("ok") is True),
              f"HubCoord {args[0]} failed (exit {proc.returncode}): {report.get('message', '')}")
        if self.generation and not (allow_offline and report.get("online") is False):
            check(report.get("online") is True and report.get("generation") == self.generation
                  and report.get("profile") == self.profile, "lost ownership of dedicated pair")
            if self.ports:
                check((report["strataPort"], report["comfyPort"]) == self.ports, "worker ports changed")
        return report

    def wait(self, predicate, label, seconds=345, during=None):
        deadline = time.monotonic() + seconds
        last = None
        while time.monotonic() < deadline:
            state = self.cli("status")
            marker = (state["phase"], state["owner"], state["pending"])
            if marker != last:
                log(*marker, "busy", state["strataBusy"], state["comfyBusy"])
                last = marker
            check(state["phase"] not in {"fault", "failed", "blocked"}, state.get("message", label))
            if during:
                check(during(), f"{label}: workload already finished, contention unproved")
            if predicate(state):
                return state
            time.sleep(0.12 if during else 0.6)
        raise TimeoutError(label)

    def active(self, target):
        self.wait(lambda s: s["phase"] == "active" and s["owner"] == target and s["pending"] == "",
                  f"waiting for {target} admission")

    def draining(self, source, target, during):
        request = self.cli("use", target)
        check(request["pending"] == target, "handoff not queued")

        def observed(state):
            check(state["pending"] == target and state["phase"] in {"queued", "draining"},
                  f"{source} drain not observed, contention unproved")
            return state["phase"] == "draining" and state["owner"] == source and state[source + "Busy"] > 0

        self.wait(observed, f"{source} drain", 60, during)

    def remaining(self):
        return api(self.comfy, "/api/prompt")["exec_info"]["queue_remaining"]

    def strata_status(self, loaded):
        s = api(self.strata, "/v1/status")
        check(s["loaded"] is loaded and s["auto_load"] is False and s["model"], "unexpected model state")
        if loaded:
            check(s.get("engine"), "missing native Strata engine version")
        return s

    def start(self):
        check(self.cli("status").get("online") is False, "another pair is already running")
        for target, option in (("strata", self.profile), ("comfy", "5120")):
            plan = self.cli("plan", target, option)
            check(plan["decision"] == "ready" and plan["strata"] == [] and plan["comfy"] == [],
                  f"{target} preflight refused: {plan['summary']}")
        start = self.cli("start", self.profile, "5120")
        check(start.get("created") is True and start.get("online") is True and start["profile"] == self.profile
              and re.fullmatch(r"[a-fA-F0-9]{12}", start["generation"]), "no proof this run created the pair")
        self.generation = start["generation"]
        self.env["AGENTHUB_EXPECT_GENERATION"] = self.generation
        log("Created generation", self.generation)
        state = self.wait(lambda s: s["phase"] == "idle" and s["ready"], "worker startup")
        a, b = state["strataPort"], state["comfyPort"]
        check(a != b and all(type(p) is int and 0 < p < 65536 for p in (a, b)), "invalid worker ports")
        self.ports = (a, b)
        self.strata, self.comfy = self.ports
        self.strata_status(False)
        check(self.remaining() == 0, "ComfyUI started busy")
        loader = api(b, "/object_info/UpscaleModelLoader")["UpscaleModelLoader"]
        field = loader["input"]["required"]["model_name"]
        options = field[1].get("options") if field[0] == "COMBO" else field[0]
        check(isinstance(options,list) and self.upscaler in options, "upscaler not installed")
        self.cli("use", "strata")
        self.active("strata")

    def forward(self):
        status = self.strata_status(True)
        self.model = status["model"]
        log("Native Strata", status["engine"], self.model)
        body = {"model": self.model, "stream": True, "max_tokens": 768, "temperature": 0.0,
                "messages": [{"role": "user", "content": "List integers from 1 to 180, one per line. No introduction."}]}
        started = threading.Event()
        with ThreadPoolExecutor(max_workers=1) as pool:
            future = pool.submit(stream, self.strata, body, started)
            while not started.wait(0.2):
                if future.done():
                    future.result()
                    raise RuntimeError("no SSE choices received")
            self.draining("strata", "comfy", lambda: not future.done())
            api(self.strata, "/v1/chat/completions", body, 409)
            api(self.comfy, "/prompt", {}, 409)
            length = future.result()
        self.active("comfy")
        self.strata_status(False)
        log("Strata drained, duplicate denied, [DONE] received, answer characters", length)

    def image(self, job_id, prefix):
        record = api(self.comfy, "/history/" + job_id)[job_id]
        check(record["status"]["status_str"] == "success" and record["status"]["completed"] is True,
              "ComfyUI history did not confirm success")
        image, = record["outputs"]["4"]["images"]
        name = image["filename"]
        check(image["type"] == "output" and not image["subfolder"] and name.startswith(prefix)
              and Path(name).name == name and name.endswith(".png"), "unexpected output identity")
        folder = (self.instances / self.generation / "comfy" / "output").resolve(strict=True)
        file = (folder / name).resolve(strict=True)
        check(file.parent == folder, "unexpected output location")
        data = file.read_bytes()
        check(data[:8] == b"\x89PNG\r\n\x1a\n" and data[12:16] == b"IHDR"
              and struct.unpack(">II", data[16:24]) == (2048, 2048)
              and data[-8:] == b"IEND\xaeB\x60\x82", "missing or invalid 4x PNG output")
        digest = hashlib.sha256(data).hexdigest()
        log("Verified 2048x2048 PNG", name, digest[:12])
        return digest

    def reverse(self):
        check(self.remaining() == 0, "unexpected existing ComfyUI work")
        jobs = {}
        for i, color in enumerate((0x225555, 0xAA66BB)):
            prefix = f"handoff_{self.generation}_{i}"
            body = graph(self.upscaler, prefix, color)
            result = api(self.comfy, "/prompt", body)
            job_id = str(uuid.UUID(result["prompt_id"]))
            check(job_id not in jobs, "duplicate ComfyUI job identifier")
            jobs[job_id] = prefix
        n = self.remaining()
        check(0 < n <= 2, f"unexpected unfinished count {n}, contention unproved")
        log("Two ComfyUI jobs accepted, unfinished at switch", n)
        self.draining("comfy", "strata", lambda: self.remaining() > 0)
        self.strata_status(False)
        api(self.comfy, "/prompt", body, 409)
        api(self.strata, "/v1/chat/completions", {}, 409)
        self.active("strata")
        check(self.remaining() == 0, "ComfyUI queue not empty")
        check(len({self.image(job, prefix) for job, prefix in jobs.items()}) == 2, "duplicate images")
        check(self.strata_status(True)["model"] == self.model, "wrong model after restoration")
        reply = api(self.strata, "/v1/chat/completions", {
            "model": self.model, "max_tokens": 256, "temperature": 0.0,
            "messages": [{"role": "user", "content": "Reply with the word ready."}]})
        text = reply["choices"][0]["message"]["content"]
        check(isinstance(text, str) and text.strip(), "restored Strata returned no answer")
        log("ComfyUI drained, duplicate denied, restored answer characters", len(text))

    def cleanup(self):
        if not self.generation:
            return
        check(self.ports, "workers not confirmed, shutdown skipped")
        deadline = time.monotonic() + 345
        while True:
            state = self.cli("status")
            check(state["ready"] and not state["paused"] and not state["pinned"]
                  and state["phase"] not in {"fault", "failed"}, "pair unavailable, shutdown skipped")
            if (state["pending"] == "" and idle(state["strataBusy"], state["comfyBusy"])
                    and idle(self.remaining(), api(self.strata, "/v1/status")["activity"]["in_flight"])):
                break
            check(time.monotonic() < deadline, "idle state not confirmed, shutdown skipped")
            time.sleep(1)
        self.cli("shutdown")
        deadline = time.monotonic() + 150
        while time.monotonic() < deadline:
            time.sleep(0.6)
            state = self.cli("status", allow_offline=True)
            if state["online"] is False:
                log("Dedicated pair offline")
                return
            check(state["phase"] not in {"blocked", "fault", "failed"}, "shutdown refused")
        raise TimeoutError("shutdown not confirmed")


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--hub", type=Path, required=True, help="path to app/tools/Coordination/HubCoord.exe")
    parser.add_argument("--profile", required=True, help="installed Strata profile id")
    parser.add_argument("--upscaler", required=True, help="installed 4x model, e.g. OmniSR_X4_DF2K.safetensors")
    parser.add_argument("--run", action="store_true", help="start dedicated services and run real GPU workloads")
    args = parser.parse_args()
    if not args.run:
        parser.error("no action taken. Supply --run to start hardware verification")
    if sys.version_info < (3, 11) or os.name != "nt":
        parser.error("requires Windows and Python 3.11+")
    trial = None
    passed = False
    try:
        trial = Trial(args)
        trial.start()
        trial.forward()
        trial.reverse()
        passed = True
    except (Exception, KeyboardInterrupt) as exc:
        log("FAIL", type(exc).__name__, str(exc))
    finally:
        if trial and trial.generation:
            try:
                trial.cleanup()
            except (Exception, KeyboardInterrupt) as exc:
                log("FAIL cleanup", trial.generation, type(exc).__name__, str(exc))
                passed = False
    if not passed:
        return 1
    log("PASS real bidirectional handoff")
    return 0


if __name__ == "__main__":
    sys.exit(main())
