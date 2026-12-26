"""Run --preview-cycle-test on a new, never displayed desktop of the interactive window station.

run-isolated-windows-tests.py uses its own window station, where WPF's render-thread failures
(0x88980406) did not occur. This desktop is never shown and takes no focus, but it SHARES THE CLIPBOARD
with the user, so only tests that never touch the clipboard may run here.
Usage: python tests/run-composited-preview-test.py path/to/ClipShelf.exe output-dir [--lab ...]
"""
import ctypes as c, ctypes.wintypes as w, pathlib, subprocess, sys, uuid
argv=[str(pathlib.Path(sys.argv[1]).resolve()),"--preview-cycle-test",str(pathlib.Path(sys.argv[2]).resolve()),*sys.argv[3:]]
u=c.WinDLL('user32',use_last_error=True);k=c.WinDLL('kernel32',use_last_error=True)
u.CreateDesktopW.argtypes=[w.LPCWSTR,w.LPCWSTR,c.c_void_p,w.DWORD,w.DWORD,c.c_void_p];u.CreateDesktopW.restype=w.HANDLE
n='ClipShelfHidden-'+uuid.uuid4().hex; d=u.CreateDesktopW(n,None,None,0,0x1ff,None); assert d
class SI(c.Structure): _fields_=[('cb',w.DWORD),('r',w.LPWSTR),('desk',w.LPWSTR),('t',w.LPWSTR)]+[(f'd{i}',w.DWORD) for i in range(8)]+[('sw',w.WORD),('cr',w.WORD),('p',c.c_void_p),('i',w.HANDLE),('o',w.HANDLE),('e',w.HANDLE)]
class PI(c.Structure): _fields_=[('hp',w.HANDLE),('ht',w.HANDLE),('pid',w.DWORD),('tid',w.DWORD)]
s=SI(); s.cb=c.sizeof(s); s.desk=n; p=PI()
k.CreateProcessW.argtypes=[w.LPCWSTR,w.LPWSTR,c.c_void_p,c.c_void_p,w.BOOL,w.DWORD,c.c_void_p,w.LPCWSTR,c.c_void_p,c.c_void_p]
k.WaitForSingleObject.argtypes=[w.HANDLE,w.DWORD]; k.TerminateProcess.argtypes=[w.HANDLE,w.UINT]; k.GetExitCodeProcess.argtypes=[w.HANDLE,c.c_void_p]
if not k.CreateProcessW(argv[0],c.create_unicode_buffer(subprocess.list2cmdline(argv)),None,None,False,0x08000000,None,None,c.byref(s),c.byref(p)): raise c.WinError(c.get_last_error())
if k.WaitForSingleObject(p.hp,100000): k.TerminateProcess(p.hp,9); print('TIMEOUT')
x=w.DWORD(); k.GetExitCodeProcess(p.hp,c.byref(x)); print('exit',x.value)
sys.exit(1 if x.value else 0)
