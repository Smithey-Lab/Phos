using System;
using System.Threading;
using System.Diagnostics;
using Phos.Presenter;
class AudioCheck
{
    static bool Silent(byte[] bytes)
    {
        // Windows sample conversion can dither silence by a few least significant bits.
        for(int i=0;i<bytes.Length;i+=2)
            if(Math.Abs((int)BitConverter.ToInt16(bytes,i))>4) return false;
        return true;
    }
    static int Main(string[] args)
    {
        if(args.Length==1 && args[0]=="--silent") { Thread.Sleep(12000); return 0; }
        try
        {
            try { new PowerPointAudio(Process.GetCurrentProcess().Id); throw new Exception("Unexpected audio source"); }
            catch(InvalidOperationException) { Console.WriteLine("OK rejects non-PowerPoint process"); }
            using(var synthetic=Process.Start(new ProcessStartInfo(args[0],"--silent"){ CreateNoWindow=true, UseShellExecute=false }))
            {
                try
                {
                    using(var audio=new PowerPointAudio(synthetic.Id))
                    {
                        Console.WriteLine("OK activated silent synthetic target");
                        int total=0;
                        for(int i=0;i<30;i++)
                        {
                            Thread.Sleep(20);
                            var bytes=audio.NextPcm();
                            if(bytes==null) continue;
                            if(bytes.Length>19200 || bytes.Length%4!=0 || !Silent(bytes))
                                throw new Exception("Unexpected data from silent target");
                            total+=bytes.Length;
                        }
                        Console.WriteLine("OK silent synthetic target, bytes "+total);
                        synthetic.Kill(); synthetic.WaitForExit();
                        try { audio.NextPcm(); throw new Exception("Kept streaming after exit"); }
                        catch(InvalidOperationException) { Console.WriteLine("OK target exit stops audio"); }
                    }
                }
                finally { if(!synthetic.HasExited) synthetic.Kill(); }
            }
            return 0;
        }
        catch(Exception ex) { Console.WriteLine(ex); return 1; }
    }
}
