using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using System.Xml.Linq;

namespace Phos
{
    static class Setup
    {
        internal static void Import(string file,string data) {
            string source=Path.GetDirectoryName(file);
            var lines=File.ReadAllLines(file);
            string songs=lines.FirstOrDefault(l=>l.StartsWith("SongsFolder="));
            if(songs==null) throw new InvalidDataException("Choose a Phos settings file.");
            int count=1;
            foreach(string line in lines.Where(l=>l.StartsWith("Profiles=") || l.StartsWith("Catalog="))) {
                var xml=XElement.Parse(line.Substring(line.IndexOf('=')+1));
                if(line.StartsWith("Profiles=")) count=xml.Elements("Operator").Count();
            }
            if(MessageBox.Show("Copy preferences and song history from "+file+" to "+data+"?\n\n"+count+" profiles\n"+songs+
                "\nSong files and logos will stay in place.","Import Phos",MessageBoxButtons.YesNo)!=DialogResult.Yes) return;
            Directory.CreateDirectory(data);
            string usage=Path.Combine(source,"Phos.song-use.txt");
            if(File.Exists(usage)) File.Copy(usage,Path.Combine(data,"Phos.song-use.txt"));
            File.Copy(file,Path.Combine(data,"Phos.settings.txt"));
        }
        static void Shortcut(string name,string exe) {
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            dynamic shortcut=shell.CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs),name+".lnk"));
            shortcut.TargetPath=exe; shortcut.WorkingDirectory=Path.GetDirectoryName(exe); shortcut.Save();
        }
        [STAThread]
        static int Main() {
            string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
#if QA
            string name="Phos QA";
#else
            string name="Phos";
#endif
            string root=Path.Combine(local,"Programs",name);
            string temp=root+"-"+Guid.NewGuid().ToString("N");
            try {
                if(Directory.Exists(root)) throw new IOException("This folder already exists. Use Software Updates or PhosRecovery.exe in "+root);
                if(MessageBox.Show("Install "+name+" for this Windows account in "+root+"?","Phos Setup",MessageBoxButtons.YesNo)!=DialogResult.Yes) return 0;
                Directory.CreateDirectory(temp);
                using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("portable.zip"))
                using(var zip=new ZipArchive(stream,ZipArchiveMode.Read)) {
                    foreach(var entry in zip.Entries) {
                        var target=Path.GetFullPath(Path.Combine(temp,entry.FullName));
                        if(!target.StartsWith(temp+"\\",StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        if(entry.Name=="") continue;
                        using(var dest=File.Open(target,FileMode.CreateNew))
                        using(var src=entry.Open()) src.CopyTo(dest);
                    }
                }
#if !QA
                File.WriteAllText(Path.Combine(temp,"installed.flag"),"1");
                var data=Update.DataAt(temp);
                Directory.CreateDirectory(data);
                if(!Directory.EnumerateFileSystemEntries(data).Any() &&
                    MessageBox.Show("Import settings from a previous Phos folder?","Phos Setup",MessageBoxButtons.YesNo)==DialogResult.Yes) {
                    var pick=new OpenFileDialog { Filter="Phos settings|Phos.settings.txt;settings.txt",InitialDirectory=Path.Combine(local,"Phos") };
                    if(pick.ShowDialog()==DialogResult.OK) Import(pick.FileName,data);
                }
#endif
                Directory.Move(temp,root);
                Shortcut(name,Path.Combine(root,"Phos.exe"));
                Shortcut(name+" Recovery",Path.Combine(root,"PhosRecovery.exe"));
                Process.Start(Path.Combine(root,"Phos.exe"));
                return 0;
            } catch(Exception e) { MessageBox.Show(e.Message,"Phos Setup"); return 1; }
        }
    }
}
