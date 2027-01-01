"""Private stdin/stdout control channel for one new Hub-owned server."""
import json
import os
import sys
import threading
from pathlib import Path

class Gate:
    def __init__(self, send):
        self.send = send
        self.mutex = threading.RLock()
        self.writes = threading.Lock()
        self.callbacks = threading.Event()
        self.sealed = True
        self.active = self.ticket = 0
        self.pending = {}
        self.broken = self.activated = self.closed = False

    def emit(self, **msg):
        with self.writes:
            self.send(msg)

    def bind(self, status, release, activate, shutdown):
        self.status, self.release, self.activate, self.shutdown = status, release, activate, shutdown
        self.callbacks.set()

    def enter(self, reserved_mib=0):
        with self.mutex:
            if self.sealed or self.broken:
                return False
            self.ticket += 1
            tid = self.ticket
            event = threading.Event()
            self.pending[tid] = [event, False]
            self.active += 1
        received = False
        try:
            self.emit(check=tid, reserveMiB=reserved_mib)
            received = event.wait(12)
        finally:
            with self.mutex:
                result = self.pending.pop(tid)
                accepted = received and result[1] and not self.sealed and not self.broken
                if not accepted:
                    self.active -= 1
        return accepted

    def leave(self):
        with self.mutex:
            self.active -= 1
            if self.active < 0:
                self.sealed = self.broken = True

    def snapshot(self):
        state = self.status()
        n = state['busy']
        if type(n) != int or n < 0 or type(state['loaded']) != bool:
            raise RuntimeError('incompatible status')
        # A submission may just have entered the native queue. Never report idle in that gap.
        return dict(busy=max(n, self.active), loaded=state['loaded'], sealed=self.sealed,
                    model=state['model'], pid=os.getpid())

    def handle(self, msg):
        op = msg['op']
        with self.mutex:
            if self.closed:
                raise RuntimeError('shutdown already attempted')
            if op == 'permit':
                pending = self.pending.get(msg['ticket'])
                if pending and not pending[0].is_set():
                    pending[1] = msg.get('ok') is True
                    pending[0].set()
                return
            if op == 'seal':
                self.sealed = True
                for pending in self.pending.values():
                    pending[1] = False
                    pending[0].set()
            if op in ('activate', 'release', 'shutdown', 'open'):
                if not self.sealed or self.broken:
                    raise RuntimeError('gate not sealed')
                if op == 'open':
                    self.sealed = False
                else:
                    if self.snapshot()['busy']:
                        raise RuntimeError('not drained')
                    if op == 'shutdown':
                        if self.snapshot()['loaded']:
                            raise RuntimeError('still resident')
                        self.closed = True
                        self.shutdown()
                        self.emit(ok=True, closed=True)
                        return
                    if op == 'activate':
                        self.activated = True
                    getattr(self, op)()
            elif op not in ('seal', 'status'):
                raise ValueError('invalid command')
            self.emit(ok=True, **self.snapshot())

    def serve(self, stream):
        self.callbacks.wait()
        try:
            self.emit(ok=True, **self.snapshot())
            for line in stream:
                try:
                    msg = json.loads(line)
                    self.handle(msg)
                    if msg['op'] == 'shutdown':
                        return
                except Exception as exc:
                    self.emit(ok=False, error=type(exc).__name__)
        finally:
            # Pipe loss revokes future admission. Already accepted work completes.
            with self.mutex:
                self.sealed = self.broken = True
                for event, _ in self.pending.values():
                    event.set()
                if not self.activated and not self.closed:
                    state = self.snapshot()
                    if not state['busy'] and not state['loaded']:
                        self.closed = True
                        self.shutdown()

def main():
    here = Path(__file__).resolve().parent
    sys.path.insert(0, str(here))
    command = os.fdopen(os.dup(0), 'rb', buffering=0)
    reply = os.fdopen(os.dup(1), 'wb', buffering=0)
    os.dup2(2, 1)
    cfg = json.loads(command.readline(65536))
    os.environ.update(HF_HUB_DISABLE_TELEMETRY="1", DO_NOT_TRACK="1", COMFYUI_DISABLE_PRODUCT_TIPS="1")
    def send(data):
        reply.write(json.dumps(data, ensure_ascii=True, allow_nan=False).encode('ascii') + b'\n')
    gate = Gate(send)
    dispatcher = threading.Thread(target=gate.serve, args=(command,), daemon=True)
    dispatcher.start()
    try:
        if cfg['kind'] == 'strata':
            import hub_strata as server
        elif cfg['kind'] == 'comfy':
            import hub_comfy as server
        else:
            raise ValueError('kind')
        server.run(cfg, gate)
        dispatcher.join(3)
    except BaseException as exc:
        gate.emit(ok=False, error=type(exc).__name__)
        raise

if __name__ == '__main__':
    main()
