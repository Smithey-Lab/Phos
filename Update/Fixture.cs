using System;
using System.IO;
using System.Threading;

[assembly:System.Reflection.AssemblyVersion("1.10.0.0")]
static class Fixture
{
    static void Main() {
        string root=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,@"..\.."));
        string id=Environment.GetEnvironmentVariable("PHOS_HEALTH");
        if(id==null) { File.WriteAllText(Path.Combine(root,"returned"),"ok"); return; }
        if(File.Exists(Path.Combine(root,"fail"))) {
            File.WriteAllText(Path.Combine(root,"Data","Phos.settings.txt"),"invalid");
            return;
        }
        using(var ready=EventWaitHandle.OpenExisting("PhosReady-"+id)) ready.Set();
        Thread.Sleep(1900);
    }
}
