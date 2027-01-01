"""Check tracked source and a clean release tree, including the embedded health archive."""
from pathlib import Path
import argparse
import io
import os
import re
import subprocess
import zipfile

RULES = [
    ("account path", rb"(?i)[a-z]:[\\/]+(?:users|documents and settings)[\\/]+[^<>%$*\\/ ]+"),
    ("local build path", rb"(?i)[a-z]:[\\/]+(?:tools|projects|workspace|home)[\\/]"),
    ("private key", rb"-----BEGIN (?:[A-Z0-9]+ )?PRIVATE KEY-----"),
    ("access token", rb"(?:gh[pousr]_|sk-(?:proj-)?|github_pat_)[A-Za-z0-9_-]{30,}"),
    ("bearer value", rb"(?i)authorization:\s*bearer [a-z0-9._-]{18,}"),
    ("local link", rb"(?i)codex:[/][/]threads/[a-f0-9-]{32,}"),
    ("private address", rb"\b(?:192\.168|10\.[0-9]{1,3}|172\.(?:1[6-9]|2[0-9]|3[01]))\.[0-9]{1,3}\.[0-9]{1,3}\b"),
]
DENY = {".sqlite", ".sqlite3", ".db", ".bak", ".lnk", ".log", ".jsonl", ".pdb", ".pyc", ".dmp", ".pem", ".pfx"}
APPS = {"AgentAccessHub.exe", "app/AgentHub.exe", "app/tools/Review/HubReview.exe",
        "app/tools/ChatGPT/ChatGPTAdminLauncher.exe", "app/tools/Permissions/AgentPermissions.exe",
        "app/tools/Strata/llm.exe", "app/tools/Strata/llm.dll", "app/tools/Strata/llm.deps.json",
        "app/tools/Strata/llm.runtimeconfig.json", "app/tools/Strata/StrataOps.Core.dll",
        "app/views/Strata/StrataOps.Core.dll", "app/views/Strata/HubView.Strata.deps.json",
        "README.md", "README.en.md", "COMPATIBILITY.md", "THIRD-PARTY.md"}
APPS.update(f"app/modules/HubProbe.{n}.exe" for n in
            "Strata Comfy Omp Shell Permissions Pi Dsh Cua Agy ChatGPT Orca Claude".split())
APPS.update(f"app/views/{n}/HubView.{n}.dll" for n in ("ChatGPT", "Permissions", "Strata"))
HEALTH = {"__main__.py", "codex_health.py", "doctor_context.py", "health_panel.py"}
issues = []

def inspect(name, data):
    if Path(name).suffix.lower() in DENY or Path(name).name.lower() in (
            "settings.json", "profiles.json", "auth.json", "config.toml", ".env", "paths.json"):
        issues.append((name, "local state file"))
    compact = data.replace(b"\0", b"")
    for label, expression in RULES:
        if re.search(expression, compact):
            issues.append((name, label))
    for secret in os.getenv("HUB_PRIVATE_DENY", "").split("|"):
        if secret and (secret.lower().encode() in compact.lower() or secret.encode("utf-16le") in data):
            issues.append((name, "operator exclusion"))

def main():
    arg = argparse.ArgumentParser()
    arg.add_argument("--app", type=Path)
    arg.add_argument("--source", action="store_true")
    args = arg.parse_args()
    if not (args.source or args.app):
        arg.error("specify --source or --app")
    if args.source:
        paths = subprocess.check_output(["git", "ls-files", "-z"]).decode("utf-8").split("\0")[:-1]
        tree = subprocess.check_output(["git", "write-tree"]).decode("ascii").strip()
        content = subprocess.check_output(["git", "archive", "--format=zip", tree])
        archive = zipfile.ZipFile(io.BytesIO(content))
        for name in paths:
            p = Path(name)
            if p.is_symlink() or p.suffix.lower() in {".exe", ".dll", ".zip"} or {"bin", "obj", "out"}.intersection(p.parts):
                issues.append((name, "build output or link"))
            data = archive.read(name)
            if p.suffix.lower() not in {".png", ".ico"}:
                data.decode("utf-8-sig")
            inspect(name, data)
        print(f"Tracked source checked: {len(paths)}")
    if args.app:
        files = {p.relative_to(args.app).as_posix() for p in args.app.rglob("*") if p.is_file()}
        if files != APPS:
            raise SystemExit(f"Unexpected or missing payload: {sorted(files ^ APPS)}")
        for name in files:
            data = (args.app / name).read_bytes()
            inspect(name, data)
            if name.endswith("ChatGPTAdminLauncher.exe"):
                with zipfile.ZipFile(io.BytesIO(data)) as z:
                    if set(z.namelist()) != HEALTH or len(z.namelist()) != len(HEALTH):
                        raise SystemExit("Unexpected health package")
                    for item in z.namelist():
                        code = z.read(item)
                        if code != Path("modules/ChatGPT/scripts", item).read_bytes():
                            raise SystemExit("Packaged health source differs from build input")
                        inspect(name + "/" + item, code)
        print(f"Distribution checked: {len(files)} files + {len(HEALTH)} embedded sources")
    for name, label in issues:
        print("Review required:", name, label)
    if issues:
        raise SystemExit(1)

if __name__ == "__main__":
    main()
