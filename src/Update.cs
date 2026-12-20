using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace Phos
{
    // Shared by the WPF client and the independent launcher. Never trust a staged file.
    internal sealed class Update
    {
        internal const string Repo = "Smithey-Lab/Phos-Releases";
        internal static readonly string[] Channels = { "Stable", "Beta", "Development" };
        internal static readonly string[] Programs = { "Phos.App.exe", "PhosPresenter.exe" };
        internal static readonly string Base = AppDomain.CurrentDomain.BaseDirectory;
        internal static string Root {
            get {
                var parent = Directory.GetParent(Base.TrimEnd('\\'));
                return parent != null && parent.Parent != null && parent.Name == "versions" && File.Exists(Path.Combine(parent.Parent.FullName,"Phos.exe"))
                    ? parent.Parent.FullName : null;
            }
        }
        internal static string DataAt(string root) {
            return File.Exists(Path.Combine(root,"installed.flag")) ?
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Phos","Data") :
                Path.Combine(root,"Data");
        }
        internal static string Data { get { return Root == null ? Base : DataAt(Root); } }
        internal static string Key {
            get {
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("update.pub"))
                    return s == null ? null : new StreamReader(s).ReadToEnd();
            }
        }
        internal static void Atomic(string file, string contents) {
            string tmp = file+"."+Guid.NewGuid().ToString("N");
            try {
                File.WriteAllText(tmp,contents);
                if(File.Exists(file)) File.Replace(tmp,file,null);
                else File.Move(tmp,file);
            } finally { File.Delete(tmp); }
        }
        internal static void Require(bool ok) { if (!ok) throw new InvalidDataException("Update verification failed."); }
        internal static string Number(string n) {
            var v = Version.Parse(n);
            Require(v.ToString(3)==n && v.Major<65535 && v.Minor<65535 && v.Build<65535);
            return n;
        }
        internal string Channel, VersionName, Notes, Hash;
        internal DateTime Date;
        internal long Length;
        internal string Asset { get { return "Phos-Update-"+VersionName+".zip"; } }
        internal string Tag { get { return "v"+VersionName+(Channel=="Stable"?"":"-"+Channel.ToLowerInvariant()); } }
        internal string Url { get { return "https://github.com/"+Repo+"/releases/download/"+Tag+"/"+Asset; } }
        internal static string Feed(string channel) {
            Require(channel=="Stable" || channel=="Beta");
            return "https://raw.githubusercontent.com/"+Repo+"/main/channels/"+channel.ToLowerInvariant()+".xml";
        }
        internal static Update Read(string file,string channel,string current) {
            Require(Channels.Contains(channel) && new FileInfo(file).Length<=65536 && Key!=null);
            var env=XElement.Parse(File.ReadAllText(file));
            byte[] payload=Convert.FromBase64String(env.Element("body").Value);
            using(var rsa=new RSACryptoServiceProvider()) {
                rsa.PersistKeyInCsp=false;
                rsa.FromXmlString(Key);
                Require(rsa.KeySize>=2048 && rsa.VerifyData(payload,"SHA256",Convert.FromBase64String(env.Element("signature").Value)));
            }
            var x=XElement.Parse(Encoding.UTF8.GetString(payload));
            Require(x.Name=="PhosUpdate" && (string)x.Attribute("schema")=="1" && (string)x.Attribute("channel")==channel);
            var u=new Update { Channel=channel,VersionName=Number((string)x.Attribute("version")),
                Date=((DateTime)x.Attribute("issued")).ToUniversalTime(), Hash=(string)x.Attribute("sha256"),
                Length=(long)x.Attribute("bytes"), Notes=x.Element("notes").Value };
            Require(u.Date<=DateTime.UtcNow.AddMinutes(10) && u.Date>DateTime.UtcNow.AddDays(-90)
                && u.Length>0 && u.Length<=128*1024*1024 && u.Notes.Length<=8000 && u.Hash.Length==64);
            Require(Version.Parse(u.VersionName)>=Version.Parse(current));
            return u;
        }
        internal static void Fetch(string url,string file,long limit) {
            var uri=new Uri(url);
            for(int i=0;i<5;i++) {
                Require(uri.Scheme=="https" && uri.IsDefaultPort && uri.UserInfo=="" &&
                    new[]{"github.com","release-assets.githubusercontent.com","raw.githubusercontent.com","objects.githubusercontent.com"}.Contains(uri.Host));
                var req=(HttpWebRequest)WebRequest.Create(uri);
                req.AllowAutoRedirect=false; req.Timeout=12000; req.ReadWriteTimeout=15000; req.UserAgent="Phos-Update";
                using(var res=(HttpWebResponse)req.GetResponse()) {
                    if((int)res.StatusCode>=300 && (int)res.StatusCode<400) {
                        uri=new Uri(uri,res.Headers["Location"]); continue;
                    }
                    Require((int)res.StatusCode==200 && res.ContentLength<=limit);
                    using(var input=res.GetResponseStream())
                    using(var output=File.Create(file)) {
                        byte[] b=new byte[65536]; int n;
                        while((n=input.Read(b,0,b.Length))>0) { Require(output.Length+n<=limit); output.Write(b,0,n); }
                        if(res.ContentLength>=0) Require(output.Length==res.ContentLength);
                    }
                    return;
                }
            }
            throw new IOException();
        }
        internal void Verify(string path,string destination) {
            using(var f=File.OpenRead(path))
            using(var sha=SHA256.Create()) {
                Require(f.Length==Length && BitConverter.ToString(sha.ComputeHash(f)).Replace("-","")==Hash);
                if(destination==null) return;
                f.Position=0;
                using(var zip=new ZipArchive(f,ZipArchiveMode.Read)) {
                    Require(zip.Entries.Count==Programs.Length);
                    foreach(string name in Programs) {
                        var e=zip.GetEntry(name);
                        Require(e!=null && e.Length>0 && e.Length<=128*1024*1024);
                        var target=Path.Combine(destination,name);
                        using(var src=e.Open())
                        using(var dst=File.Open(target,FileMode.CreateNew)) {
                            byte[] buf=new byte[65536]; int n;
                            while((n=src.Read(buf,0,buf.Length))>0) { Require(dst.Length+n<=e.Length); dst.Write(buf,0,n); }
                            Require(dst.Length==e.Length);
                        }
                        Require(AssemblyName.GetAssemblyName(target).Version.ToString(3)==VersionName);
                    }
                }
            }
        }
    }
}
