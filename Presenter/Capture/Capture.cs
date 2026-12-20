using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;

namespace Phos.Presenter
{
    public sealed class CaptureSource : IDisposable
    {
        [ComImport, Guid("3E68D4BD-7135-4D10-8018-9FB6D9F33FA1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IInitializeWithWindow { void Initialize(IntPtr window); }

        [DllImport("d3d11.dll")]
        static extern int D3D11CreateDevice(IntPtr adapter,int driver,IntPtr dll,uint flags,IntPtr levels,
            int levelCount,int sdk,out IntPtr device,out int feature,out IntPtr context);

        [DllImport("d3d11.dll")]
        static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgi,out IntPtr graphics);

        static IDirect3DDevice CreateDevice()
        {
            IntPtr device=IntPtr.Zero, context=IntPtr.Zero, dxgi=IntPtr.Zero, graphics=IntPtr.Zero;
            try
            {
                int feature;
                int hr=D3D11CreateDevice(IntPtr.Zero,1,IntPtr.Zero,32,IntPtr.Zero,0,7,out device,out feature,out context);
                if(hr<0) hr=D3D11CreateDevice(IntPtr.Zero,5,IntPtr.Zero,32,IntPtr.Zero,0,7,out device,out feature,out context);
                Marshal.ThrowExceptionForHR(hr);
                var iid=new Guid("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(device,ref iid,out dxgi));
                Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi,out graphics));
                return (IDirect3DDevice)Marshal.GetObjectForIUnknown(graphics);
            }
            finally
            {
                if(graphics!=IntPtr.Zero) Marshal.Release(graphics);
                if(dxgi!=IntPtr.Zero) Marshal.Release(dxgi);
                if(context!=IntPtr.Zero) Marshal.Release(context);
                if(device!=IntPtr.Zero) Marshal.Release(device);
            }
        }

        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out int pid);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd,uint type);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd,int attribute,out int value,int bytes);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd,System.Text.StringBuilder text,int max);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd,System.Text.StringBuilder text,int max);
        delegate bool WindowCallback(IntPtr hwnd,IntPtr data);
        [DllImport("user32.dll")] static extern bool EnumWindows(WindowCallback callback,IntPtr data);

        internal sealed class SlideShow
        {
            readonly IntPtr hwnd;
            readonly int pid;
            readonly uint thread;
            readonly string title,kind;
            readonly long started;

            internal static bool Eligible(string process,string windowClass,string caption)
            {
                if(!String.Equals(process,"POWERPNT",StringComparison.OrdinalIgnoreCase)) return false;
                if(windowClass=="screenClass") return true;
                if(windowClass!="PPTFrameClass") return false;
                // Office 16 uses double spaces around the separator and may append " - PowerPoint".
                // Normalize this local value only. Check() compares the unmodified window text.
                caption=String.Join(" ",caption.Split((char[])null,StringSplitOptions.RemoveEmptyEntries));
                if(caption.IndexOf("Presenter View",StringComparison.OrdinalIgnoreCase)>=0) return false;
                const string label="PowerPoint Slide Show";
                return caption.Equals(label,StringComparison.OrdinalIgnoreCase) ||
                    caption.StartsWith(label+" - ",StringComparison.OrdinalIgnoreCase) ||
                    caption.EndsWith(" - "+label,StringComparison.OrdinalIgnoreCase);
            }

            internal SlideShow(IntPtr window)
            {
                hwnd=window;
                thread=GetWindowThreadProcessId(hwnd,out pid);
                if(thread==0 || pid<=0) throw Ended();
                kind=Text(true);
                title=Text(false);
                using(var process=System.Diagnostics.Process.GetProcessById(pid))
                {
                    if(!Eligible(process.ProcessName,kind,title)) throw Ended();
                    started=process.StartTime.Ticks;
                }
                Check();
            }

            string Text(bool readClass)
            {
                var text=new System.Text.StringBuilder(readClass ? 256 : 2048);
                int count=readClass ? GetClassName(hwnd,text,text.Capacity) : GetWindowText(hwnd,text,text.Capacity);
                if(count>=text.Capacity-1 || (readClass && count==0)) throw Ended();
                return text.ToString();
            }

            static InvalidOperationException Ended()
            {
                return new InvalidOperationException("The PowerPoint slideshow ended or changed. Select a running slide show.");
            }

            internal void Check()
            {
                int owner,cloaked;
                if(GetWindowThreadProcessId(hwnd,out owner)!=thread || owner!=pid ||
                    GetAncestor(hwnd,2)!=hwnd || !IsWindowVisible(hwnd) || IsIconic(hwnd) ||
                    DwmGetWindowAttribute(hwnd,14,out cloaked,4)!=0 || cloaked!=0 ||
                    Text(true)!=kind || Text(false)!=title) throw Ended();
                using(var process=System.Diagnostics.Process.GetProcessById(pid))
                    if(process.StartTime.Ticks!=started || process.HasExited) throw Ended();
            }

            public override string ToString()
            {
                return (title.Length==0 ? "PowerPoint full screen" : title)+"  (PID "+pid+")";
            }

            internal CaptureSource Open()
            {
                Check();
                var source=new CaptureSource(CreateItem(hwnd));
                source.guard=this;
                try { Check(); return source; }
                catch { source.Dispose(); throw; }
            }
        }

        internal static SlideShow[] RunningShows()
        {
            var shows=new System.Collections.Generic.List<SlideShow>();
            EnumWindows((hwnd,unused)=>{
                try
                {
                    if(!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
                    var kind=new System.Text.StringBuilder(256);
                    GetClassName(hwnd,kind,256);
                    if(kind.ToString()=="screenClass" || kind.ToString()=="PPTFrameClass")
                        shows.Add(new SlideShow(hwnd));
                }
                catch { } // Windows can vanish during enumeration. Never offer an unverifiable one.
                return true;
            },IntPtr.Zero);
            return shows.ToArray();
        }

        SlideShow guard;
        internal static CaptureSource FromSlideShow(IntPtr hwnd)
        {
            return new SlideShow(hwnd).Open();
        }
        [DllImport("combase.dll",CharSet=CharSet.Unicode)]
        static extern int WindowsCreateString(string value,int length,out IntPtr result);
        [DllImport("combase.dll")]
        static extern int WindowsDeleteString(IntPtr value);
        [DllImport("combase.dll")]
        static extern int RoGetActivationFactory(IntPtr name,ref Guid iid,[MarshalAs(UnmanagedType.Interface)] out IInterop factory);

        [ComImport,Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IInterop { void CreateForWindow(IntPtr hwnd,ref Guid guid,out IntPtr item); }

        static GraphicsCaptureItem CreateItem(IntPtr hwnd)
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
                factory.CreateForWindow(hwnd,ref type,out result);
                try { return (GraphicsCaptureItem)Marshal.GetObjectForIUnknown(result); }
                finally { Marshal.Release(result); }
            }
            finally { WindowsDeleteString(cls); }
        }

        public static async Task<CaptureSource> PickAsync(IntPtr ownerWindow)
        {
            if(ownerWindow==IntPtr.Zero) throw new ArgumentException("Show the presenter window first.");
            if(!GraphicsCaptureSession.IsSupported()) throw new NotSupportedException("Windows screen capture is unavailable.");
            var picker=new GraphicsCapturePicker();
            ((IInitializeWithWindow)(object)picker).Initialize(ownerWindow);
            var target=await Wait(picker.PickSingleItemAsync());
            return target==null ? null : new CaptureSource(target);
        }

        static Task<T> Wait<T>(Windows.Foundation.IAsyncOperation<T> operation)
        {
            var pending=new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            operation.Completed=(op,status)=>{
                try { pending.TrySetResult(op.GetResults()); }
                catch(Exception ex) { pending.TrySetException(ex); }
            };
            return pending.Task;
        }

        [ComImport, Guid("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMemoryBufferByteAccess { void GetBuffer(out IntPtr data,out uint size); }

        readonly object sync=new object();
        const DirectXPixelFormat Format=DirectXPixelFormat.B8G8R8A8UIntNormalized;
        GraphicsCaptureItem item;
        IDirect3DDevice device;
        Direct3D11CaptureFramePool pool;
        GraphicsCaptureSession session;
        SizeInt32 size;
        volatile bool closed;
        bool disposed;
        int counter;
        public string Name { get; private set; }

        public static CaptureSource Synthetic() { return new CaptureSource(null); }

        internal CaptureSource(GraphicsCaptureItem source)
        {
            if(source==null) { Name="Synthetic test pattern"; return; }
            try
            {
                item=source;
                item.Closed+=OnClosed;
                size=item.Size;
                Validate(size);
                Name=item.DisplayName;
                device=CreateDevice();
                pool=Direct3D11CaptureFramePool.CreateFreeThreaded(device,Format,2,size);
                session=pool.CreateCaptureSession(item);
                try { session.IsCursorCaptureEnabled=false; } catch { } // Optional on older Windows builds.
                session.StartCapture();
            }
            catch { Dispose(); throw; }
        }

        static void Validate(SizeInt32 value)
        {
            if(value.Width<1 || value.Height<1 || value.Width>16384 || value.Height>16384 ||
                (long)value.Width*value.Height>34000000)
                throw new InvalidOperationException("Restore the slideshow window or select a smaller display.");
        }

        void OnClosed(GraphicsCaptureItem sender,object args) { closed=true; }

        public void Dispose()
        {
            lock(sync)
            {
                if(disposed) return;
                disposed=true;
                if(item!=null) item.Closed-=OnClosed;
                if(session!=null) session.Dispose();
                if(pool!=null) pool.Dispose();
                if(device!=null) device.Dispose();
            }
        }

        public byte[] NextJpeg()
        {
            lock(sync)
            {
                if(disposed) throw new ObjectDisposedException("CaptureSource");
                if(closed) throw new InvalidOperationException("The shared window has closed.");
                if(item==null) return Pattern();
                if(guard!=null) guard.Check();
                SizeInt32 fresh;
                using(var frame=pool.TryGetNextFrame())
                {
                    if(frame==null) return null;
                    fresh=frame.ContentSize;
                    Validate(fresh);
                    if(fresh.Width==size.Width && fresh.Height==size.Height)
                    {
                        using(var image=Wait(SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface)).GetAwaiter().GetResult())
                        using(var buffer=image.LockBuffer(BitmapBufferAccessMode.Read))
                        using(var reference=buffer.CreateReference())
                        {
                            var layout=buffer.GetPlaneDescription(0);
                            IntPtr bits; uint bytes;
                            ((IMemoryBufferByteAccess)reference).GetBuffer(out bits,out bytes);
                            if(layout.Width!=size.Width || layout.Height!=size.Height) return null; // stale surface during resize
                            if(layout.Stride<size.Width*4 ||
                                layout.StartIndex<0 || layout.StartIndex+(long)layout.Stride*size.Height>bytes)
                                throw new InvalidOperationException("Invalid capture layout. "+layout.Width+"x"+layout.Height+" stride "+layout.Stride+" bytes "+bytes+" vs "+size.Width+"x"+size.Height);
                            using(var bitmap=new Bitmap(size.Width,size.Height,layout.Stride,PixelFormat.Format32bppRgb,IntPtr.Add(bits,layout.StartIndex)))
                            {
                                var jpeg=Encode(bitmap);
                                if(closed) throw new InvalidOperationException("The shared window has closed.");
                                if(guard!=null) guard.Check();
                                return jpeg;
                            }
                        }
                    }
                }
                // Frame data outside ContentSize is undefined. Drop the frame completely on resize.
                pool.Recreate(device,Format,2,fresh);
                size=fresh;
                return null;
            }
        }

        static readonly ImageCodecInfo Jpeg=ImageCodecInfo.GetImageEncoders().First(c=>c.FormatID==ImageFormat.Jpeg.Guid);
        internal static byte[] Encode(Bitmap bitmap)
        {
            double scale=Math.Min(1,Math.Min(1920.0/bitmap.Width,1080.0/bitmap.Height));
            if(scale<1)
            {
                using(var scaled=new Bitmap(bitmap,Math.Max(1,(int)(bitmap.Width*scale)),Math.Max(1,(int)(bitmap.Height*scale))))
                    return Encode(scaled);
            }
            using(var output=new MemoryStream())
            using(var options=new EncoderParameters(1))
            {
                options.Param[0]=new EncoderParameter(Encoder.Quality,85L);
                bitmap.Save(output,Jpeg,options);
                return output.ToArray();
            }
        }

        byte[] Pattern()
        {
            using(var image=new Bitmap(1280,720))
            {
                using(var g=Graphics.FromImage(image))
                using(var font=new Font("Segoe UI",42))
                {
                    g.Clear(Color.FromArgb(24,35,45));
                    g.FillRectangle(Brushes.Teal,0,0,1280,96);
                    g.DrawString("Phos Presenter",font,Brushes.White,42,8);
                    g.DrawString("Synthetic frame "+(++counter),font,Brushes.White,42,300);
                    g.FillRectangle(Brushes.White,(counter*16)%1220,570,60,60);
                }
                return Encode(image);
            }
        }
    }
}
