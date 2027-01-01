"""One isolated Strata 0.1.92 text server per Hub worker. Never attach to a running server."""
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import threading


_SERVER_SHA256 = "808a1bb50dc780a0d8bf00cb9312a61bd0418f8cfc980f863b8bd08dc0f77b4e"
_READ = {"/health", "/v1/status", "/v1/models", "/models"}
_INFER = {"/completion", "/v1/chat/completions", "/v1/responses", "/v1/messages"}


def _upstream(control):
    root = Path(control).resolve(strict=True)
    source = root / "serve" / "server.py"
    if ((root / "VERSION").read_text(encoding="utf-8").strip() != "0.1.92"
            or hashlib.sha256(source.read_bytes()).hexdigest() != _SERVER_SHA256):
        raise RuntimeError("unreviewed Strata control build")
    sys.dont_write_bytecode = True
    # The upstream debug stream would otherwise include message previews.
    os.environ.pop("STRATA_DEBUG", None)
    sys.path.insert(0, str(root))
    from serve import server
    if Path(server.__file__).resolve() != source:
        raise RuntimeError("unexpected Strata import")
    return server


class _Child(subprocess.Popen):
    # Upstream has several fatal-error and startup-timeout fallbacks. A lost
    # protocol must leave the worker blocked until exit can be proved.
    def terminate(self):
        raise OSError("forced shutdown disabled")

    kill = terminate


def _engine(server, cfg, work):
    exe = cfg["exe"]

    def spawn(what, args, **kwargs):
        if args[:2] != [exe, "--serve"]:
            raise RuntimeError("unexpected auxiliary process")
        return _Child(args, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0), **kwargs)

    # Dedicated worker only. Bypass Strata's orphan sweep and lifeline Job.
    server.end_leftover_engines = lambda *_: None
    server.popen = spawn
    server.START_RETRIES = 0

    class Engine(server.StrataEngine):
        def close(self):
            proc = self.proc
            if proc is None:
                return
            if proc.poll() is None:
                if not self.alive() or getattr(self, "closing", False):
                    raise RuntimeError("unconfirmed engine state")
                self.closing = True
                proc.stdin.write("QUIT\n")
                proc.stdin.flush()
                proc.stdin.close()
                proc.wait(timeout=server.ENGINE_QUIT_WAIT_S)
            if proc.poll() is None:
                raise RuntimeError("engine has not exited")
            # The process is already reaped. Only dispose pipes and the pump.
            super().close()

        def restart(self):
            if self.proc is not None and self.proc.poll() is None:
                raise RuntimeError("engine process still present")
            super().restart(tries=1)

    env = server.child_env(cfg, offline=True)
    for key in ("STRATA_DEBUG", "STRATA_API_KEY", "STRATA_TELEMETRY_KEY"):
        env.pop(key, None)
    return Engine(exe, cfg["args"], cwd=str(work), env=env, lazy=True)


def _profile(config):
    cfg = json.loads(Path(config["profile"]).read_text(encoding="utf-8-sig"))
    exe = Path(cfg["exe"]).resolve(strict=True)
    if (exe != Path(config["exe"]).resolve(strict=True) or exe.name.lower() != "strata.exe"
            or not config["model"] or cfg["model_name"] != config["model"]
            or cfg.get("drafting") != "manual" or cfg.get("gpu") != 0
            or cfg.get("parallel", 1) != 1 or cfg.get("arch", "qwen4exp") != "qwen4exp"
            or any(cfg.get(k) for k in ("images", "vision", "replicas", "split", "user_args",
                                        "mcp_servers", "before_load", "api_keys", "layer_split"))):
        raise ValueError("unsupported Strata profile or mismatched worker identity")
    build = json.loads((exe.parent / "BUILD.json").read_text(encoding="utf-8"))
    if build.get("version") != "0.1.91" or build.get("commit") != "4258c7b218e6":
        raise ValueError("unreviewed Strata engine build")
    if any(not k.startswith("STRATA_") for k in cfg.get("env", {})):
        raise ValueError("unsupported engine environment")
    # Only known single-card, text-only Qwen3.8 flags. Keep learned profiles
    # read-only, including across reloads. Never use the source log or cwd.
    files = {"--native", "--pack", "--ple-gguf", "--expert-profile", "--draft-model",
             "--embd-gguf", "--mtp-draft-vocab"}
    values = {"--expert-cache", "--prefill", "--max-context", "--kv", "--kv-resident",
              "--vram-reserve-mib", "--ple-row-cache", "--ple-io", "--conversation-cache-min-free-mib",
              "--pool-workers", "--pcie-frac", "--prompt-cache", "--conversation-cache-rewind-keep",
              "--conversation-cache-park-gain", "--conversation-cache-mib", "--draft",
              "--draft-fallback", "--spec", "--draft-conf"}
    args = []
    source = iter(cfg["args"])
    for key in source:
        if key == "--prompt-cache-spread":
            args.append(key)
            continue
        value = next(source, None)
        if not isinstance(value, str) or value.startswith("-") or key in args:
            raise ValueError("invalid Strata engine arguments")
        if key in {"--expert-profile-save", "--expert-profile-save-every"}:
            continue
        if key in files:
            if not Path(value).is_absolute() or not Path(value).exists():
                raise ValueError("missing engine input")
        elif key not in values:
            raise ValueError("unreviewed Strata engine flag")
        args.extend((key, value))
    if not {"--native", "--pack", "--max-context"}.issubset(args):
        raise ValueError("incomplete Strata profile")
    return {**cfg, "exe": str(exe), "args": args}


def _service(server, engine, tokenizer, template, model, cfg):
    permit = threading.local()

    class Service(server.Service):
        def ensure_loaded(self):
            # Every upstream request also calls load(), including retry after
            # an engine crash. Only the explicit activation thread can start it.
            if getattr(permit, "active", False):
                return super().ensure_loaded()
            if not self.loaded():
                raise server.GpuBusy("Hub activation required", retry_after=2)

        def activate(self):
            permit.active = True
            try:
                self.load()
            finally:
                permit.active = False

        def v1_status(self):
            return {**super().v1_status(), "auto_load": False}

    svc = Service(engine, tokenizer, template, model_name=model,
                  sampling_defaults=server.sampling_defaults_from_config(cfg),
                  fit_max_tokens=cfg.get("fit_max_tokens") is not False)
    svc.offline = True
    svc.api_monitor = False
    svc.host_names = server.host_names_for("127.0.0.1")
    key = os.environ.get("STRATA_API_KEY") or cfg.get("api_key", "")
    svc.api_key = server.api_key_of("" if server.explicit_no_key(key) else key)
    svc.strict_model, svc.any_model = True, False
    svc.config_effort = cfg.get("reasoning_effort")
    if "reasoning_budget_tokens" in cfg:
        svc.reasoning_budget_configured = True
        svc.reasoning_budget_tokens = cfg["reasoning_budget_tokens"]
        svc.reasoning_budget({})
    return svc


def _real_service(server, config):
    cfg = _profile(config)
    import strata_tokenizer
    directory = Path(cfg["tokenizer"])

    def read(name):
        return (directory / name).read_text(encoding="utf-8")

    meta = json.loads(read("tokenizer.json"))
    vocab = json.loads(read("vocab.json"))
    tokens = [None] * len(vocab)
    for text, index in vocab.items():
        tokens[index] = text
    tokenizer = strata_tokenizer.Tokenizer(
        tokens, [line for line in read("merges.txt").split("\n") if line],
        json.loads(read("token_type.json")), meta.get("pre") or "qwen35",
        meta.get("special_ids") or None, normalizer=meta.get("normalizer"))
    template = server.ChatTemplate(directory / "chat_template.jinja")
    if cfg.get("effort_position") == "end":
        role = tokenizer.encode("system", parse_special=True)
        if len(role) != 1:
            raise ValueError("unsupported effort token")
        cfg["args"].extend(("--tail-role-token", str(role[0])))
    engine = _engine(server, cfg, Path(config["work"]).resolve(strict=True))
    svc = _service(server, engine, tokenizer, template, cfg["model_name"], cfg)
    svc.model_arch = "qwen4exp"
    svc.set_family(None)
    svc.effort_end = cfg.get("effort_position") == "end"
    return svc


def _status(svc):
    info = svc.v1_status()
    busy = info["activity"]["in_flight"]
    with svc.status_lock:
        reserved = svc.admission_reserved
    if (type(busy) is not int or busy < 0 or type(reserved) is not int or reserved < 0
            or type(info["loaded"]) is not bool or info["model"] != svc.model):
        raise RuntimeError("invalid Strata status")
    proc = getattr(svc.engine, "proc", None)
    if proc is not None and proc.poll() is None and (
            not info["loaded"] or getattr(svc.engine, "closing", False)):
        raise RuntimeError("unconfirmed Strata child exit")
    return {"loaded": info["loaded"], "busy": max(busy, reserved), "model": svc.model}


def _handler(server, svc, gate):
    class Handler(server.make_handler(svc)):
        def do_GET(self):
            if self.path.partition("?")[0].rstrip("/") in _READ:
                return super().do_GET()
            self._json(403, {"error": {"message": "read endpoint disabled"}})

        def do_POST(self):
            if (self.headers.get("Origin") or self.headers.get("Sec-Fetch-Site")
                    or self.path.partition("?")[0].rstrip("/") not in _INFER):
                self._json(403, {"error": {"message": "control endpoint disabled"}})
                return
            if not gate.enter():
                self._json(409, {"error": {"message": "Hub admission paused"}})
                return
            try:
                if not svc.loaded() or getattr(svc.engine, "closing", False):
                    self._json(409, {"error": {"message": "Hub activation required"}})
                    return
                super().do_POST()
                self.wfile.flush()
            finally:
                gate.leave()

    return Handler


def _serve(server, svc, port, gate):
    def idle():
        state = _status(svc)
        if state["busy"]:
            raise RuntimeError("Strata is busy")
        return state["loaded"]

    def release():
        loaded = idle()
        result = svc.unload()
        if result != ("unloaded" if loaded else "not loaded") or idle():
            raise RuntimeError("Strata did not unload")

    def activate():
        if not idle():
            svc.activate()
        if not idle():
            raise RuntimeError("Strata did not load")

    def shutdown():
        if idle():
            raise RuntimeError("unload before shutdown")
        httpd.shutdown()

    if idle():
        raise RuntimeError("Strata must start unloaded")
    with server.Server(("127.0.0.1", port), _handler(server, svc, gate)) as httpd:
        httpd.svc = svc
        gate.bind(lambda: _status(svc), release, activate, shutdown)
        httpd.serve_forever(poll_interval=0.2)


def run(config: dict, gate) -> None:
    server = _upstream(config["control"])
    _serve(server, _real_service(server, config), config["port"], gate)
