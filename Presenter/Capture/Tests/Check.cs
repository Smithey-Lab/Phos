using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using Windows.Graphics.Capture;

namespace Phos.Presenter
{
    static class Check
    {
        [DllImport("combase.dll",CharSet=CharSet.Unicode)]
        static extern int WindowsCreateString(string value,int length,out IntPtr result);
        [DllImport("combase.dll")]
        static extern int WindowsDeleteString(IntPtr value);
        [DllImport("combase.dll")]
        static extern int RoGetActivationFactory(IntPtr name,ref Guid iid,[MarshalAs(UnmanagedType.Interface)] out IInterop factory);

        [ComImport,Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IInterop { void CreateForWindow(IntPtr hwnd,ref Guid guid,out IntPtr item); }

        static GraphicsCaptureItem ForTestWindow(Form test)
        {
            string name="Windows.Graphics.Capture.GraphicsCaptureItem";
            IntPtr cls;
            Marshal.ThrowExceptionForHR(WindowsCreateString(name,name.Length,out cls));
            try
            {
                IInterop factory;
                var iid=typeof(IInterop).GUID;
                Marshal.ThrowExceptionForHR(RoGetActivationFactory(cls,ref iid,out factory));
                IntPtr result;
                var type=new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
                factory.CreateForWindow(test.Handle,ref type,out result);
                try { return (GraphicsCaptureItem)Marshal.GetObjectForIUnknown(result); }
                finally { Marshal.Release(result); }
            }
            finally { WindowsDeleteString(cls); }
        }

        static void Assert(bool ok,string label)
        {
            if(!ok) throw new Exception(label);
            Console.WriteLine("OK "+label);
        }

        static void Pump(int ms)
        {
            var sw=System.Diagnostics.Stopwatch.StartNew();
            while(sw.ElapsedMilliseconds<ms){Application.DoEvents(); Thread.Sleep(10);}
        }

        static void Confirm(CaptureSource source,Form window,Color color,int width,int height)
        {
            window.Size=new Size(width,height);
            window.BackColor=color;
            var task=Task.Run(()=>{
                for(int i=0;i<90;i++)
                {
                    var jpeg=source.NextJpeg();
                    if(jpeg!=null)
                    using(var stream=new MemoryStream(jpeg))
                    using(var bitmap=new Bitmap(stream))
                    {
                        var c=bitmap.GetPixel(5,5);
                        if(Math.Abs(c.R-color.R)+Math.Abs(c.G-color.G)+Math.Abs(c.B-color.B)<20 &&
                            bitmap.Width==Math.Min(width,1920) && bitmap.Height==Math.Min(height,1080)) return true;
                    }
                    Thread.Sleep(20);
                }
                return false;
            });
            while(!task.IsCompleted) { window.Refresh(); Pump(40); }
            Assert(task.GetAwaiter().GetResult(),"Captures synthetic "+color.Name+" window "+width+"x"+height);
        }

        [STAThread]
        static int Main()
        {
            try
            {
                using(var large=new Bitmap(2560,1440))
                using(var scaled=Image.FromStream(new MemoryStream(CaptureSource.Encode(large))))
                    Assert(scaled.Width==1920 && scaled.Height==1080,"Oversized image reduced to 1080p");
                var pattern=CaptureSource.Synthetic();
                using(var image=Image.FromStream(new MemoryStream(pattern.NextJpeg())))
                    Assert(image.Width==1280 && image.Height==720,"Synthetic JPEG size");
                pattern.Dispose(); pattern.Dispose();
                try { pattern.NextJpeg(); throw new Exception("Disposed source produced frames"); }
                catch(ObjectDisposedException) { Console.WriteLine("OK disposed synthetic capture"); }
                using(var test=new Form { ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,
                    Location=new Point(Screen.PrimaryScreen.Bounds.Right-32,Screen.PrimaryScreen.Bounds.Bottom-32),FormBorderStyle=FormBorderStyle.None,BackColor=Color.Teal,Size=new Size(640,360) })
                {
                    test.Show(); test.TopMost=true; test.Refresh();
                    Pump(100);
                    Assert(GraphicsCaptureSession.IsSupported(),"Capture support");
                    using(var source=new CaptureSource(ForTestWindow(test)))
                    {
                        Confirm(source,test,Color.Teal,640,360);
                        Confirm(source,test,Color.DarkRed,640,360);
                        Confirm(source,test,Color.DarkBlue,800,600);
                        Confirm(source,test,Color.Green,1920,1080);
                        test.Close();
                        Pump(400);
                        var detected=Task.Run(()=>{
                            try { source.NextJpeg(); return false; }
                            catch(InvalidOperationException) { return true; }
                        });
                        while(!detected.IsCompleted) Pump(10);
                        Assert(detected.GetAwaiter().GetResult(),"Closure invalidates capture");
                    }
                }
                return 0;
            }
            catch(Exception ex) { Console.WriteLine(ex); return 1; }
        }
    }
}
