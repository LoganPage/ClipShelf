using System.Diagnostics;
using System.Text.Json;
using ClipShelf.SyncTransport;

internal static class CliSmoke
{
    public static async Task Run(TransportNode peer, string directory, List<Guid> keys, Action<bool,string> check)
    {
        string root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root,"tools","SyncTransportCli")))
            root=Directory.GetParent(root)?.FullName ?? throw new DirectoryNotFoundException();
        string cli=Path.Combine(root,"tools","SyncTransportCli","bin","Release","net8.0-windows10.0.19041.0","SyncTransportCli.dll");
        Process Start(string command)
        {
            var info=new ProcessStartInfo("dotnet") {UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(string arg in new[]{cli,command,"--state-dir",directory,"--name","CLI Windows","--host","127.0.0.1","--port",peer.ListeningPort.ToString()}) info.ArgumentList.Add(arg);
            return Process.Start(info)!;
        }
        async Task<string> Line(Process process)
        {
            while (true)
            {
                string? result=await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
                if (result?.StartsWith("READY ") == true) continue;
                return result ?? throw new IOException("CLI exited unexpectedly: " + await process.StandardError.ReadToEndAsync());
            }
        }
        void Kill(Process process) { if(!process.HasExited) { process.Kill(true); process.WaitForExit(); } }
        string? expectedCode=null;
        peer.Confirm=(prompt,_)=>{expectedCode=prompt.Code; return Task.FromResult(true);};
        peer.OpenPairingWindow(); Task listener=peer.ListenAsync(0);
        using(var pair=Start("pair"))
        {
            try
            {
                string prompt=await Line(pair);
                using(var state=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory,"sync-state.json"))))
                    keys.Add(state.RootElement.GetProperty("DeviceId").GetGuid());
                check(prompt.StartsWith("PAIR ") && prompt.Split(' ')[1]==expectedCode,"CLI pair displays matching six-digit code");
                await pair.StandardInput.WriteLineAsync("y"); await pair.StandardInput.FlushAsync();
                check(await Line(pair)=="PAIRED","CLI y confirms pair");
                await pair.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                check(pair.ExitCode==0,"CLI pair exits successfully");
            }
            finally { Kill(pair); }
        }
        using(var connect=Start("connect"))
        {
            try
            {
                await connect.StandardInput.WriteLineAsync("CLI transport text"); await connect.StandardInput.FlushAsync();
                check((await Line(connect)).StartsWith("QUEUED 1 "),"CLI stdin queues text in established/reconnecting flow");
                using(var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(12)))
                    while(peer.ReceivedThrough(keys[^1])<1) await Task.Delay(20,timeout.Token);
                check(true,"CLI text reaches TLS peer");
                peer.SendText("must not appear in logs");
                string received=await Line(connect);
                check(received.StartsWith("RECV ") && received.Split(' ').Length==5 && !received.Contains("must not"),"CLI emits required RECV metadata without text");
            }
            finally { Kill(connect); }
        }
        // The caller owns peer lifetime; terminating our child leaves no unrelated processes.
    }
}
