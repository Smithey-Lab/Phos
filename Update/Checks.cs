using System;
using System.IO;
namespace Phos {
    static class Checks {
        static int Main(string[] args) {
            try {
                if(args[0]=="url") Update.Fetch("http://example.invalid/","unused",1);
                else Update.Read(args[0],args[1],args[2]).Verify(args[3],args[4]);
                return 0;
            } catch(Exception) { return 1; }
        }
    }
}
