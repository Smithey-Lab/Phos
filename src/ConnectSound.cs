using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Phos
{
    // Keep only a short queue. waveOutReset discards pending audio on a cut.
    internal sealed class ConnectSound : IDisposable
    {
        [StructLayout(LayoutKind.Sequential, Pack=2)]
        struct Format
        {
            public ushort Tag, Channels;
            public uint Rate, Bytes;
            public ushort Align, Bits, Extra;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Header
        {
            public IntPtr Data;
            public uint Length, Recorded;
            public IntPtr User;
            public uint Flags, Loops;
            public IntPtr Next, Reserved;
        }
        [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr device,int id,ref Format format,IntPtr cb,IntPtr user,int flags);
        [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr device,IntPtr header,int size);
        [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr device,IntPtr header,int size);
        [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr device,IntPtr header,int size);
        [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr device);
        [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr device);

        readonly Queue<IntPtr> queue=new Queue<IntPtr>();
        readonly int size=Marshal.SizeOf(typeof(Header));
        IntPtr device;
        int pending,level;
        bool disposed;
        internal volatile bool Failed;

        void Reap()
        {
            while(queue.Count>0)
            {
                IntPtr ptr=queue.Peek();
                if(waveOutUnprepareHeader(device,ptr,size)!=0) break;
                pending-=Marshal.ReadInt32(ptr,IntPtr.Size);
                Marshal.FreeHGlobal(queue.Dequeue());
            }
        }
        internal void Set(int gain)
        {
            lock(queue)
            {
                level=Math.Max(0,Math.Min(100,gain));
                if(level==0 && device!=IntPtr.Zero)
                {
                    waveOutReset(device);
                    Reap();
                    if(waveOutClose(device)==0) device=IntPtr.Zero;
                }
            }
        }
        internal void Push(byte[] pcm)
        {
            lock(queue)
            {
                if(disposed || level==0 || Failed) return;
                if(device==IntPtr.Zero)
                {
                    var format=new Format { Tag=1, Channels=2, Rate=48000, Bytes=192000, Align=4, Bits=16 };
                    if(waveOutOpen(out device,-1,ref format,IntPtr.Zero,IntPtr.Zero,0)!=0)
                    { Failed=true; return; }
                }
                Reap();
                if(pending>=23040 || queue.Count>=16) return;
                for(int i=0;i<pcm.Length;i+=2)
                {
                    int sample=(short)(pcm[i] | pcm[i+1]<<8)*level/100;
                    pcm[i]=(byte)sample;
                    pcm[i+1]=(byte)(sample>>8);
                }
                var ptr=Marshal.AllocHGlobal(size+pcm.Length);
                var header=new Header { Data=IntPtr.Add(ptr,size), Length=(uint)pcm.Length };
                Marshal.StructureToPtr(header,ptr,false);
                Marshal.Copy(pcm,0,header.Data,pcm.Length);
                if(waveOutPrepareHeader(device,ptr,size)!=0)
                { Marshal.FreeHGlobal(ptr); Failed=true; return; }
                queue.Enqueue(ptr);
                pending+=pcm.Length;
                if(waveOutWrite(device,ptr,size)!=0) { Failed=true; Set(0); }
            }
        }
        public void Dispose() { lock(queue) { disposed=true; Set(0); } }
    }
}