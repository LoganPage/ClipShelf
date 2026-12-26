"""Run a Windows GUI test on its own window station (including a private clipboard).

This keeps a running installed clipboard manager from collecting test fixtures.
Usage: python tests/run-isolated-windows-tests.py path/to/ClipShelf.exe --sync-test output-dir
The target must exit within five minutes; only this wrapper's child is terminated on timeout.
"""
import ctypes as c, ctypes.wintypes as w, subprocess, pathlib, uuid, sys, json
u=c.WinDLL('user32',use_last_error=True);k=c.WinDLL('kernel32',use_last_error=True)
u.CreateWindowStationW.argtypes=[w.LPCWSTR,w.DWORD,w.DWORD,c.c_void_p];u.CreateWindowStationW.restype=w.HANDLE
u.GetProcessWindowStation.restype=w.HANDLE
u.SetProcessWindowStation.argtypes=[w.HANDLE];u.SetProcessWindowStation.restype=w.BOOL
u.CreateDesktopW.argtypes=[w.LPCWSTR,w.LPCWSTR,c.c_void_p,w.DWORD,w.DWORD,c.c_void_p];u.CreateDesktopW.restype=w.HANDLE
u.CloseDesktop.argtypes=[w.HANDLE];u.CloseWindowStation.argtypes=[w.HANDLE]
class SI(c.Structure):
 _fields_=[('cb',w.DWORD),('lpReserved',w.LPWSTR),('lpDesktop',w.LPWSTR),('lpTitle',w.LPWSTR),('dwX',w.DWORD),('dwY',w.DWORD),('dwXSize',w.DWORD),('dwYSize',w.DWORD),('dwXCountChars',w.DWORD),('dwYCountChars',w.DWORD),('dwFillAttribute',w.DWORD),('dwFlags',w.DWORD),('wShowWindow',w.WORD),('cbReserved2',w.WORD),('lpReserved2',c.c_void_p),('hStdInput',w.HANDLE),('hStdOutput',w.HANDLE),('hStdError',w.HANDLE)]
class PI(c.Structure):_fields_=[('hProcess',w.HANDLE),('hThread',w.HANDLE),('dwProcessId',w.DWORD),('dwThreadId',w.DWORD)]
k.CreateProcessW.argtypes=[w.LPCWSTR,w.LPWSTR,c.c_void_p,c.c_void_p,w.BOOL,w.DWORD,c.c_void_p,w.LPCWSTR,c.POINTER(SI),c.POINTER(PI)];k.CreateProcessW.restype=w.BOOL
k.WaitForSingleObject.argtypes=[w.HANDLE,w.DWORD];k.GetExitCodeProcess.argtypes=[w.HANDLE,c.POINTER(w.DWORD)];k.CloseHandle.argtypes=[w.HANDLE]
broker=None
broker_args=[]
if '--self-test' in sys.argv:
 broker_path=pathlib.Path(__file__).resolve().parent/'HotKeyBroker/bin/Release/net8.0-windows10.0.19041.0/HotKeyBroker.exe'
 if not broker_path.exists():raise RuntimeError('Build tests/HotKeyBroker -c Release first.')
 pipe_name='ClipShelfHotKeyTest-'+uuid.uuid4().hex
 broker=subprocess.Popen([str(broker_path),pipe_name],creationflags=subprocess.CREATE_NO_WINDOW)
 broker_args=['--test-hotkey-pipe',pipe_name]
name='ClipShelfTest-'+uuid.uuid4().hex
station=u.CreateWindowStationW(name,0,0x37f,None)
if not station:raise c.WinError(c.get_last_error())
old=u.GetProcessWindowStation();desk=None
try:
 if not u.SetProcessWindowStation(station):raise c.WinError(c.get_last_error())
 desk=u.CreateDesktopW('Default',None,None,0,0x1ff,None)
 if not desk:raise c.WinError(c.get_last_error())
 if not u.SetProcessWindowStation(old):raise c.WinError(c.get_last_error())
 exe=pathlib.Path(sys.argv[1]).resolve();args=sys.argv[2:]+broker_args
 si=SI();si.cb=c.sizeof(si);si.lpDesktop=name+'\\Default';pi=PI()
 command=c.create_unicode_buffer(subprocess.list2cmdline([str(exe),*args]))
 if not k.CreateProcessW(str(exe),command,None,None,False,0x08000000,None,str(pathlib.Path.cwd()),c.byref(si),c.byref(pi)):raise c.WinError(c.get_last_error())
 print('ISOLATED_WINDOW_STATION',name,'PID',pi.dwProcessId,flush=True)
 wait=k.WaitForSingleObject(pi.hProcess,420000)
 if wait!=0:
  k.TerminateProcess.argtypes=[w.HANDLE,w.UINT];k.TerminateProcess(pi.hProcess,1);k.WaitForSingleObject(pi.hProcess,10000)
  print('ISOLATED_TEST_TIMEOUT',flush=True)
 code=w.DWORD();k.GetExitCodeProcess(pi.hProcess,c.byref(code));print('ISOLATED_EXIT',code.value,flush=True)
 k.CloseHandle(pi.hThread);k.CloseHandle(pi.hProcess)
 result=code.value
finally:
 u.SetProcessWindowStation(old)
 if desk:u.CloseDesktop(desk)
 u.CloseWindowStation(station)
 if broker is not None:
  try:broker.wait(timeout=5)
  except subprocess.TimeoutExpired:broker.kill();broker.wait()

sys.exit(result)
