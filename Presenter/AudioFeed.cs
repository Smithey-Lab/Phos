using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace Phos.Presenter
{
    // One worker owns the COM audio source for its entire lifetime.
    internal class AudioFeed
    {
        readonly int pid;
        readonly ConcurrentQueue<byte[]> packets = new ConcurrentQueue<byte[]>();
        internal volatile bool Stopped, Failed;

        internal AudioFeed(int processId) { pid = processId; }

        internal virtual void Start()
        {
            Task.Factory.StartNew(delegate {
                try
                {
                    using (var source = new PowerPointAudio(pid))
                    {
                        while (!Stopped)
                        {
                            byte[] packet = source.NextPcm();
                            if (packet != null) Push(packet);
                            Thread.Sleep(12);
                        }
                    }
                }
                catch { Failed = true; }
            }, TaskCreationOptions.LongRunning);
        }

        protected void Push(byte[] packet)
        {
            if (packet.Length == 0 || packet.Length > 19200 || packet.Length % 4 != 0)
                throw new ArgumentException("Invalid audio block.");
            packets.Enqueue(packet);
            byte[] discarded;
            while (packets.Count > 4) packets.TryDequeue(out discarded);
        }

        internal byte[] Take()
        {
            byte[] data;
            return !Failed && packets.TryDequeue(out data) ? data : null;
        }
    }
}
