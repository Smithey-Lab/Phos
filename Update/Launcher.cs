using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Forms;

namespace Phos
{
    static class Launcher
    {
        static readonly string root=Update.Base;
        static string PathAt(params string[] names) { return Path.Combine(root,Path.Combine(names)); }
        static string ProgramAt(string version) { return PathAt("versions",Update.Number(version),Update.Programs[0]); }
        static string state=PathAt("active.txt"), journal=PathAt("pending.txt");
        static bool Busy() {
            return new[]{"Phos.App","PhosPresenter","Phos-test"}.Any(n=>Process.GetProcessesByName(n).Length!=0)
                || Process.GetProcessesByName("Phos").Any(p=>p.Id!=Process.GetCurrentProcess().Id);
        }
        static string Snapshot() {
            string id=Guid.NewGuid().ToString("N");
            string target=PathAt("Backups",id);
            Directory.CreateDirectory(target);
            foreach(var path in Directory.GetFiles(Update.DataAt(root)))
                File.Copy(path,Path.Combine(target,Path.GetFileName(path)));
            return id;
        }
        static void Recover() {
            if(!File.Exists(journal)) return;
            var pending=File.ReadAllLines(journal);
            if(File.ReadAllLines(state)[0]!=pending[0]) {
                var id=Guid.ParseExact(pending[1],"N").ToString("N");
                var saved=PathAt("Backups",id,"Phos.settings.txt");
                var data=Path.Combine(Update.DataAt(root),"Phos.settings.txt");
                if(File.Exists(saved)) {
                    var tmp=data+".restore";
                    File.Copy(saved,tmp,true);
                    if(File.Exists(data)) File.Replace(tmp,data,null);
                    else File.Move(tmp,data);
                }
            }
            File.Delete(journal);
        }
        static bool SameBuild(string installed,string verified) {
            if((File.GetAttributes(installed)&FileAttributes.ReparsePoint)!=0 ||
                Directory.GetFileSystemEntries(installed).Length!=Update.Programs.Length) return false;
            using(var sha=SHA256.Create()) {
                foreach(var name in Update.Programs) {
                    string path=Path.Combine(installed,name);
                    if(!File.Exists(path) || (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) return false;
                    using(var a=File.OpenRead(path))
                    using(var b=File.OpenRead(Path.Combine(verified,name))) {
                        if(a.Length!=b.Length || !sha.ComputeHash(a).SequenceEqual(sha.ComputeHash(b))) return false;
                    }
                }
            }
            return true;
        }
        static string Stage(string channel,string current) {
            var release=Update.Read(PathAt("Cache",channel+".xml"),channel,current);
            string number=release.VersionName;
            Update.Require(Version.Parse(number)>Version.Parse(current));
            string work=PathAt("versions",Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            try {
                release.Verify(PathAt("Cache",release.Asset),work);
                string final=PathAt("versions",number);
                if(Directory.Exists(final)) {
                    // A retry after rollback can reuse an identical, fully verified copy.
                    if(SameBuild(final,work)) return number;
                    Directory.Move(final,work+"-previous");
                }
                Directory.Move(work,final);
            } finally {
                if(Directory.Exists(work)) {
                    foreach(var name in Update.Programs) File.Delete(Path.Combine(work,name));
                    Directory.Delete(work);
                }
            }
            return number;
        }
        static void TryVersion(string next,string current) {
            string id=Snapshot();
            Update.Atomic(journal,next+"\n"+id);
            using(var ready=new EventWaitHandle(false,EventResetMode.ManualReset,"PhosReady-"+id)) {
                var start=new ProcessStartInfo(ProgramAt(next)){UseShellExecute=false};
                start.EnvironmentVariables["PHOS_HEALTH"]=id;
                using(var child=Process.Start(start)) {
                    for(int i=0;i<600;i++) {
                        if(child.HasExited) break;
                        if(!ready.WaitOne(100)) continue;
                        if(child.WaitForExit(1500)) break;
                        Update.Atomic(state,next+"\n"+current);
                        File.Delete(journal);
                        return;
                    }
                    if(!child.HasExited) return; // No forced shutdown. The old pointer remains authoritative.
                }
            }
            Recover();
            Process.Start(ProgramAt(current));
        }
        [STAThread]
        static int Main(string[] args) {
            try {
                bool recovery=Path.GetFileNameWithoutExtension(Application.ExecutablePath)=="PhosRecovery";
                bool change=args.Length==3 && args[0]=="--change";
                if(change) {
                    Process caller=null;
                    try { caller=Process.GetProcessById(int.Parse(args[1])); } catch(ArgumentException){}
                    if(caller!=null && !caller.WaitForExit(30000)) return 2;
                }
                using(var gate=File.Open(PathAt("maintenance.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)) {
                    if((change || recovery || File.Exists(journal)) && Busy()) return 2;
                    Directory.CreateDirectory(Update.DataAt(root));
                    Recover();
                    var versions=File.ReadAllLines(state);
                    string current=Update.Number(versions[0]);
                    if(!change && !recovery) {
                        Process.Start(ProgramAt(current),String.Join(" ",args.Select(a=>"\""+a.Replace("\"","")+"\"")));
                        return 0;
                    }
                    if(recovery && (versions.Length<2 || MessageBox.Show("Restore Phos "+versions[1]+"? Your current library and preferences will be retained.",
                        "Phos Recovery",MessageBoxButtons.YesNo)!=DialogResult.Yes)) {
                        if(versions.Length<2) MessageBox.Show("There is no previous installation yet.","Phos Recovery");
                        return 0;
                    }
                    try {
                        string next=recovery || args[2]=="restore" ? versions[1] : Stage(args[2],current);
                        Update.Require(File.Exists(ProgramAt(next)) && !Busy());
                        TryVersion(next,current);
                    } catch {
                        if(!Busy()) { Recover(); Process.Start(ProgramAt(current)); }
                        throw;
                    }
                }
                return 0;
            } catch(Exception) {
                if(!Busy()) MessageBox.Show("Phos could not complete maintenance. Check disk space and file access. Use PhosRecovery.exe if needed.","Phos");
                return 1;
            }
        }
    }
}
