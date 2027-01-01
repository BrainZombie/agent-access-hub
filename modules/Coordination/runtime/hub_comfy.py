"""Opt-in ComfyUI process. No files are installed into ComfyUI."""
import asyncio
import hashlib
import os
from pathlib import Path
import sys
import threading

# A change to queue/worker ordering needs a new integration test. Discovery in
# the regular Hub still works independently of this stricter write adapter.
SUPPORTED = {
    "main.py": "5ed5f544570ef172488cf471bb92e4ae6979dd553abab2b04ba1e481be046c7b",
    "server.py": "519a51b529ff62fb6441791980ae78e32adc3ab378e98c1c4948a61fef48af9b",
    "execution.py": "f8eed24377304a837b4a9a0e354b9c395c1bbd53e6fbb1ee16ac4b0b2fbb0d0c",
    "comfy/model_management.py": "ee289bdd66a9c0230fc4263698e68593205dabac04319b60810cbf971161421d",
}

def run(config, gate):
    root = Path(config['root']).resolve(strict=True)
    work = Path(config['work']).resolve(strict=True)
    if any(hashlib.sha256((root / name).read_bytes()).hexdigest() != digest
           for name, digest in SUPPORTED.items()):
        raise RuntimeError("ComfyUI adapter mismatch")
    os.chdir(work)
    sys.path.insert(0, str(root))
    port = config['port']
    sys.argv = [str(root / 'main.py'), '--listen', '127.0.0.1', '--port', str(port),
                '--disable-auto-launch', '--disable-all-custom-nodes', '--disable-assets',
                '--disable-partner-nodes', '--offline', '--disable-metadata', '--disable-product-tips',
                '--max-concurrent-workflows', '1', '--database-url', 'sqlite:///:memory:']
    for name in ('input', 'output', 'temp', 'user'):
        directory = work / name
        directory.mkdir(exist_ok=True)
        sys.argv.extend(['--' + name + '-directory', str(directory)])
    if config.get("cpu"):
        sys.argv.append('--cpu')
    import main
    import torch
    from aiohttp import web
    from comfy import model_management as mm

    loop, server, _ = main.start_comfyui()
    q = server.prompt_queue
    stopped = asyncio.Event()
    flushed = threading.Event()
    consuming = threading.local()
    read_flags = q.get_flags
    reset_executor = main.execution.PromptExecutor.reset
    empty_cache = mm.soft_empty_cache

    # Complete only after the native worker has processed its free flag,
    # including executor reset and allocator cleanup, never on submission.
    def flags(reset=True):
        result = read_flags(reset)
        if reset and result.get('free_memory') is True:
            consuming.release = "requested"
        return result

    def reset(executor):
        result = reset_executor(executor)
        if getattr(consuming, 'release', None) == "requested":
            consuming.release = "reset"
        return result

    def flush(*args, **kwargs):
        result = empty_cache(*args, **kwargs)
        if getattr(consuming, 'release', None) == "reset":
            consuming.release = None
            flushed.set()
        return result

    q.get_flags = flags
    main.execution.PromptExecutor.reset = reset
    mm.soft_empty_cache = flush

    @web.middleware
    async def admit(request, handler):
        if (request.headers.get("Origin") or request.headers.get("Sec-Fetch-Site")
                or request.host not in (f"127.0.0.1:{port}", f"localhost:{port}")):
            raise web.HTTPForbidden()
        if request.method == 'GET' and (request.path in (
                '/system_stats', '/api/system_stats', '/prompt', '/api/prompt',
                '/view', '/api/view', '/object_info', '/api/object_info',
                '/features', '/api/features', '/ws', '/api/ws') or
                request.path.startswith(('/history/', '/api/history/', '/object_info/', '/api/object_info/'))):
            return await handler(request)
        if request.method != 'POST' or request.path not in ('/prompt', '/api/prompt'):
            raise web.HTTPForbidden(text='Dedicated Hub API instance')
        # This API instance has no web page. Reject browser submissions and
        # cross-origin requests, even from a page on another loopback port.
        reserved = torch.cuda.memory_reserved(0) // (1024 * 1024) if torch.cuda.is_initialized() else 0
        if not await asyncio.to_thread(gate.enter, reserved):
            raise web.HTTPConflict(text='Hub admission paused')
        try:
            return await handler(request)
        finally:
            gate.leave()

    server.app.middlewares.insert(0, admit)

    def status():
        return dict(loaded=bool(mm.loaded_models()), busy=q.get_tasks_remaining(), model='ComfyUI')

    def release():
        if q.get_tasks_remaining() != 0:
            raise RuntimeError("queue changed")
        flushed.clear()
        q.set_flag('free_memory', True)
        if not flushed.wait(60) or q.get_tasks_remaining() or mm.loaded_models():
            raise RuntimeError("release unconfirmed")

    async def host():
        await server.setup()
        runner = web.AppRunner(server.app, access_log=None)
        await runner.setup()
        try:
            await web.TCPSite(runner, '127.0.0.1', port).start()
            server.address, server.port = '127.0.0.1', port
            publisher = asyncio.create_task(server.publish_loop())
            gate.bind(status, release, lambda: None, lambda: loop.call_soon_threadsafe(stopped.set))
            await stopped.wait()
            publisher.cancel()
            await asyncio.gather(publisher, return_exceptions=True)
        finally:
            await runner.cleanup()
            await server.client_session.close()
            server.asset_manager.shutdown()
    loop.run_until_complete(host())
