using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;

namespace Phos
{
    // WinForms exposes one screen per desktop source. Cloned physical targets
    // appear as multiple active Windows display paths sharing a source.
    internal static class DisplaySafety
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct Source
        {
            public uint Low, High, Id, Mode, Flags;
        }
        [StructLayout(LayoutKind.Explicit, Size=72)]
        internal struct PathInfo
        {
            [FieldOffset(0)] public Source Source;
        }
        [StructLayout(LayoutKind.Explicit, Size=64)]
        struct ModeInfo { [FieldOffset(0)] public int Type; }

        [DllImport("user32.dll")]
        static extern int GetDisplayConfigBufferSizes(uint flags,out uint paths,out uint modes);
        [DllImport("user32.dll")]
        static extern int QueryDisplayConfig(uint flags,ref uint paths,[Out] PathInfo[] path,
            ref uint modes,[Out] ModeInfo[] mode,IntPtr topology);

        internal static bool Cloned(PathInfo[] paths,uint count)
        {
            var sources=new HashSet<Tuple<uint,uint,uint>>();
            for(int i=0;i<count;i++)
            {
                var s=paths[i].Source;
                if(!sources.Add(Tuple.Create(s.High,s.Low,s.Id))) return true;
            }
            return false;
        }

        internal static bool? Read()
        {
            const uint active=2;
            for(int i=0;i<3;i++)
            {
                uint n,m;
                if(GetDisplayConfigBufferSizes(active,out n,out m)!=0 || n==0 || n>4096 || m>16384) return null;
                var paths=new PathInfo[n];
                int result=QueryDisplayConfig(active,ref n,paths,ref m,new ModeInfo[m],IntPtr.Zero);
                if(result==122) continue; // topology changed while allocating
                if(result!=0 || n==0) return null;
                return Cloned(paths,n);
            }
            return null;
        }
    }

    public partial class OperatorWindow
    {
        bool? mirrored;
        const string MirrorWarning="Windows is duplicating displays. Private slides may be visible. Press Windows + P and choose Extend.";
        bool OutputLocked { get { return outputEnabled && Pref.LockOutput; } }
        bool BlockRoute()
        {
            if(!OutputLocked) return false;
            ShowError("Output locked. Unlock it in Displays before switching screens.");
            return true;
        }
        void CheckTopology()
        {
            if(!TestMode) mirrored=DisplaySafety.Read();
        }
        void DisplayWarning(Panel panel)
        {
            CheckTopology();
            if(mirrored==false || (TestMode && !mirrored.HasValue)) return;
            var line=CopyLine(mirrored==true ? MirrorWarning : "Could not verify mirroring. Check Windows + P before presenting.");
            line.Foreground=Warn;
            panel.Children.Add(line);
        }
        void UseLocalWindow()
        {
            if(BlockRoute()) return;
            settings.Projector="window";
            settings.Save();
            ApplyProjector(true);
        }
    }
}
