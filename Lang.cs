using System;
using System.IO;
using System.Globalization;
namespace CpuWatch {
    internal static class Lang {
        internal static bool English {get;private set;}
        internal static string T(string ru,string en){return English?en:ru;}
        static string Folder {get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CpuWatch");}}
        internal static void Init(string[] args){
            string choice=CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            try{choice=File.ReadAllText(Path.Combine(Folder,"language.txt")).Trim();}catch(IOException){}catch(UnauthorizedAccessException){}
            if(Array.IndexOf(args,"--ru")>=0)choice="ru";
            if(Array.IndexOf(args,"--en")>=0)choice="en";
            English=choice!="ru";
            var culture=CultureInfo.GetCultureInfo(English?"en-US":"ru-RU");
            CultureInfo.DefaultThreadCurrentCulture=CultureInfo.DefaultThreadCurrentUICulture=culture;
            CultureInfo.CurrentCulture=CultureInfo.CurrentUICulture=culture;
        }
        internal static void Switch(){
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Combine(Folder,"language.txt"),English?"ru":"en");
        }
    }
}
