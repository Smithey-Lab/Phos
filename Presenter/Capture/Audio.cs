using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Phos.Presenter
{
    // This is an opt-in process tree. Never fall back to endpoint capture.
    public sealed class PowerPointAudio : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Blob { public int Size; public IntPtr Data; }
        [StructLayout(LayoutKind.Sequential)]
        struct Variant { public long Type; public Blob Buffer; }
        [StructLayout(LayoutKind.Sequential, Pack=2)]
        struct WaveFormat
        {
            public ushort Format, Channels;
            public uint Rate, BytesPerSecond;
            public ushort Alignment, Bits, Extra;
        }

        [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioClient
        {
            void Initialize(int mode,uint flags,long duration,long period,ref WaveFormat format,IntPtr guid);
            void GetBufferSize();
            void GetStreamLatency();
            void GetCurrentPadding();
            void IsFormatSupported();
            void GetMixFormat();
            void GetDevicePeriod();
            void Start();
            void Stop();
            void Reset();
            void SetEventHandle();
            void GetService(ref Guid id,[MarshalAs(UnmanagedType.IUnknown)]out object service);
        }

        [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ICapture
        {
            void GetBuffer(out IntPtr data,out int frames,out int flags,IntPtr position,IntPtr timestamp);
            void ReleaseBuffer(int frames);
            void GetNextPacketSize(out int frames);
        }

        [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IOperation
        {
            void GetActivateResult(out int status,[MarshalAs(UnmanagedType.IUnknown)]out object client);
        }

        [ComVisible(true),Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface ICompleted { void ActivateCompleted(IOperation operation); }

        [ComVisible(true),Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IAgileObject { }

        [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
        public sealed class Handler : ICompleted, IAgileObject
        {
            internal readonly TaskCompletionSource<object> Result=new TaskCompletionSource<object>();
            public void ActivateCompleted(IOperation operation)
            {
                try
                {
                    int status;
                    object activated;
                    operation.GetActivateResult(out status,out activated);
                    Marshal.ThrowExceptionForHR(status);
                    Result.TrySetResult(activated);
                }
                catch(Exception ex) { Result.TrySetException(ex); }
            }
        }

        [DllImport("Mmdevapi.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
        static extern int ActivateAudioInterfaceAsync(string path,ref Guid iid,ref Variant args,
            ICompleted callback,out IOperation operation);

        static IAudioClient Activate(int pid)
        {
            var id=typeof(IAudioClient).GUID;
            var args=new Variant { Type=65, Buffer=new Blob { Size=12,Data=Marshal.AllocCoTaskMem(12) } };
            IOperation op=null;
            var callback=new Handler();
            try
            {
                // AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK, PID, INCLUDE_TARGET_PROCESS_TREE.
                Marshal.Copy(new[]{1,pid,0},0,args.Buffer.Data,3);
                Marshal.ThrowExceptionForHR(ActivateAudioInterfaceAsync(@"VAD\Process_Loopback",ref id,ref args,callback,out op));
                if(!callback.Result.Task.Wait(5000)) throw new TimeoutException("PowerPoint audio did not respond.");
                return (IAudioClient)callback.Result.Task.Result;
            }
            finally
            {
                Marshal.FreeCoTaskMem(args.Buffer.Data);
                GC.KeepAlive(op);
                GC.KeepAlive(callback);
            }
        }

        static bool IsPowerPoint(Process process)
        {
            return !process.HasExited && string.Equals(Path.GetFileName(process.MainModule.FileName),"POWERPNT.EXE",StringComparison.OrdinalIgnoreCase)
                && process.SessionId==Process.GetCurrentProcess().SessionId;
        }

        public static int[] Running()
        {
            var ids=new System.Collections.Generic.List<int>();
            foreach(var process in Process.GetProcessesByName("POWERPNT"))
            using(process)
            {
                try { if(IsPowerPoint(process)) ids.Add(process.Id); }
                catch(System.ComponentModel.Win32Exception) { }
                catch(InvalidOperationException) { }
            }
            return ids.ToArray();
        }

        Process process;
        IAudioClient client;
        ICapture capture;

        public PowerPointAudio(int pid)
        {
            try
            {
                process=Process.GetProcessById(pid);
                if(!IsPowerPoint(process)) throw new InvalidOperationException("Select a running PowerPoint process.");
                // Keep a handle to this instance so exit or replacement invalidates sharing.
                var handle=process.Handle;
                client=Activate(pid);
                var fmt=new WaveFormat { Format=1,Channels=2,Rate=48000,BytesPerSecond=192000,Alignment=4,Bits=16 };
                client.Initialize(0,0x80020000u,2000000,0,ref fmt,IntPtr.Zero);
                object service;
                var id=typeof(ICapture).GUID;
                client.GetService(ref id,out service);
                capture=(ICapture)service;
                CheckProcess();
                client.Start();
            }
            catch { Dispose(); throw; }
        }

        void CheckProcess()
        {
            if(process==null) throw new ObjectDisposedException("PowerPointAudio");
            if(process.HasExited) throw new InvalidOperationException("PowerPoint closed. Audio stopped.");
        }

        public byte[] NextPcm()
        {
            CheckProcess();
            using(var packet=new MemoryStream())
            {
                while(true)
                {
                    int count;
                    capture.GetNextPacketSize(out count);
                    if(count==0) break;
                    if(count<0 || count>4800) throw new InvalidDataException("Unexpected audio packet.");
                    if(packet.Length+count*4>19200) break;
                    IntPtr data;
                    int frames,flags;
                    capture.GetBuffer(out data,out frames,out flags,IntPtr.Zero,IntPtr.Zero);
                    if(frames==0) break;
                    try
                    {
                        if(frames!=count) throw new InvalidDataException("Audio packet changed.");
                        var buffer=new byte[frames*4];
                        if((flags & 2)==0) Marshal.Copy(data,buffer,0,buffer.Length);
                        packet.Write(buffer,0,buffer.Length);
                    }
                    finally { capture.ReleaseBuffer(frames); }
                }
                CheckProcess();
                return packet.Length==0 ? null : packet.ToArray();
            }
        }

        public void Dispose()
        {
            if(client!=null) { try { client.Stop(); } catch(COMException) { } }
            if(capture!=null) { Marshal.ReleaseComObject(capture); capture=null; }
            if(client!=null) { Marshal.ReleaseComObject(client); client=null; }
            if(process!=null) { process.Dispose(); process=null; }
        }
    }
}
