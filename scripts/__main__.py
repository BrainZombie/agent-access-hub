import ctypes
import sys

zh = "--zh" in sys.argv
try:
    if ctypes.windll.shell32.IsUserAnAdmin():
        raise PermissionError
    if sys.version_info < (3, 11):
        raise ImportError
    from health_panel import main
    main(zh)
except Exception as error:
    msg = ("请使用普通权限运行，并检查 Python 3.11+ 与 Tk 安装。" if zh else
           "Run as a standard user with Python 3.11+ and Tk installed.")
    ctypes.windll.user32.MessageBoxW(0, msg + "\n" + type(error).__name__, "ChatGPT Health", 16)
