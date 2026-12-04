using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using PhasmoEditor.Core;

internal static class RegressionTests
{
    private static int passed;
    private const string Save = "\uFEFF{\r\n \"PlayersMoney\":{\"value\":1000},\r\n \"NewLevel\":{\"value\":20},\"Prestige\":{\"value\":2},\r\n \"playedMaps\":{12:2,\"12\":7},\"LocalPlayerOutfit\":{{\"low\":4096,\"high\":0}:{\"materialOption\":0}},\r\n \"unknown\":[18446744073709551616000,1.2300,1e+009,\"\\u0410\\n\\\\\\\"\",null,true,false,{\"x\":1,\"x\":2}]\r\n}\t\n";
    public static void Run()
    {
        Test("standard JSON", () => Equal(Es3NodeKind.Object, Parse("{\"a\":1}").Root.Kind));
        Test("numeric keys", () => Equal(Es3KeyKind.NumericKey, Parse("{12:2}").Root.Properties[0].Key.Kind));
        Test("object keys", () => Equal(Es3KeyKind.ObjectKey, Parse("{{\"low\":4096,\"high\":0}:null}").Root.Properties[0].Key.Kind));
        Test("mixed key types", () => Equal(3, Parse("{12:1,\"12\":2,{}:3}").Root.Properties.Count));
        Test("numeric and string keys remain distinct", () =>
        {
            var edit = new Es3TextEditor(Parse("{12:1,\"12\":2}")); edit.SetInteger(9,"12"); Equal("{12:1,\"12\":9}",edit.Apply());
        });
        Test("nested object keys", () => Equal(Es3KeyKind.ObjectKey, Parse("{{{\"x\":1}:2}:3}").Root.Properties[0].Key.Node.Properties[0].Key.Kind));
        Test("duplicates preserved", () => Equal("{\"x\":1,\"x\":2}",new Es3TextEditor(Parse("{\"x\":1,\"x\":2}")).Apply()));
        Test("duplicate edited key refused", () => Throws<FormatException>(()=>new Es3TextEditor(Parse("{\"x\":1,\"x\":2}")).SetInteger(4,"x")));
        Test("escaped duplicate key refused", () => Throws<FormatException>(()=>Parse("{\"x\":1,\"\\u0078\":2}").Root.RequiredProperty("x")));
        Test("large integer raw text", () => Equal("184467440737095516160000", Parse("[184467440737095516160000]").Root.Items[0].RawText));
        Test("fraction and exponent text preserved", () => Equal("[1.2300,-0,1E+009,-2.5e-2]",new Es3TextEditor(Parse("[1.2300,-0,1E+009,-2.5e-2]")).Apply()));
        Test("escaped strings and Unicode", () => Equal("\"\\/\b\f\n\r\tА😀", Parse("[\"\\\"\\\\\\/\\b\\f\\n\\r\\t\\u0410\\uD83D\\uDE00\"]").Root.Items[0].StringValue));
        Test("nested objects and arrays", () => Equal(Es3NodeKind.Array,Parse("{\"a\":[{},[1,true,null]]}").Root.RequiredProperty("a").Kind));
        Test("empty collections", () => Equal(0,Parse("{\"a\":[],\"b\":{}}").Root.RequiredProperty("a").Items.Count));
        string[] invalid = ["", "{", "[", "{12:", "{\"x\":1,}", "[1,]", "[01]", "[-]", "[1.]", "[1e]", "[+1]", "[NaN]", "{true:1}", "[\"\\q\"]", "[\"\\u12xz\"]", "[\"\\u123\"]", "[\"a\n\"]", "[\"abc", "{}x", "{}\0", "[truefalse]", "[1 2]"];
        for(int i=0;i<invalid.Length;i++) { string input=invalid[i]; Test("invalid input " + i,()=>Throws<Es3ParseException>(()=>Parse(input))); }
        Test("depth limit",()=>Throws<Es3ParseException>(()=>Parse(new string('[',130)+"0"+new string(']',130))));
        Test("size limit",()=>Throws<Es3ParseException>(()=>Parse(new string(' ',Es3Document.MaxTextLength+1))));
        Test("node limit",()=>Throws<Es3ParseException>(()=>Parse("["+string.Join(',',Enumerable.Repeat("0",Es3Document.MaxNodes))+"]")));
        Test("no-op keeps exact text",()=>Equal(Save,new Es3TextEditor(Parse(Save)).Apply()));
        Test("one value only",()=> { var e=new Es3TextEditor(Parse(Save)); e.SetInteger(50000,"PlayersMoney","value"); Equal(Save.Replace("\"value\":1000","\"value\":50000"),e.Apply()); });
        Test("multiple edits with changing lengths",()=>
        {
            var e=new Es3TextEditor(Parse(Save)); e.SetInteger(1,"PlayersMoney","value"); e.SetInteger(123456,"NewLevel","value"); e.SetInteger(0,"Prestige","value");
            Equal(Save.Replace("\"value\":1000","\"value\":1").Replace("\"value\":20","\"value\":123456").Replace("\"value\":2}","\"value\":0}"),e.Apply());
        });
        Test("overlapping edits refused",()=> {var e=new Es3TextEditor(Parse("{\"x\":1}")); e.SetInteger(2,"x"); Throws<InvalidOperationException>(()=>e.SetInteger(3,"x"));});
        Test("fractional edited field refused",()=>Throws<FormatException>(()=>new Es3TextEditor(Parse("{\"x\":1.25}")).SetInteger(2,"x")));
        Test("missing path refused",()=>Throws<FormatException>(()=>new Es3TextEditor(Parse("{}")).SetInteger(2,"x")));
        Test("legacy Decode Encode Decode preserves exact text",()=>
        {
            var doc=SaveService.Decode(Encrypt(Encoding.UTF8.GetBytes(Save)));
            Equal(Save,SaveService.Decode(SaveService.Encode(doc)).OriginalText);
        });
        Test("full encrypted edit cycle",()=>WithSave(path=>
        {
            var service=new SaveService(); service.Save(service.Load(path),50000,20,2);
            Equal(Save.Replace("\"value\":1000","\"value\":50000"),service.Load(path).Document.OriginalText);
        }));
        Test("unique backups and exact bytes",()=>WithSave(path=>
        {
            var service=new SaveService(); byte[] original=File.ReadAllBytes(path);
            string first=service.Save(service.Load(path),2,3,4); Bytes(original,File.ReadAllBytes(first));
            byte[] updated=File.ReadAllBytes(path); string second=service.Save(service.Load(path),20,30,40);
            True(first!=second); Bytes(updated,File.ReadAllBytes(second)); Bytes(original,File.ReadAllBytes(first));
        }));
        Test("no-op avoids file writes and backup creation",()=>WithSave(path=>
        {
            var service=new SaveService(); var original=File.ReadAllBytes(path); var stamp=File.GetLastWriteTimeUtc(path);
            Equal("",service.Save(service.Load(path),1000,20,2)); Bytes(original,File.ReadAllBytes(path)); Equal(stamp,File.GetLastWriteTimeUtc(path)); Equal(0,SaveService.Backups(path).Length);
        }));
        Test("ES3 backup restoration exact",()=>WithSave(path=>
        {
            var service=new SaveService(); var original=File.ReadAllBytes(path); string backup=service.Save(service.Load(path),5,6,7);
            service.Restore(service.Load(path),backup); Bytes(original,File.ReadAllBytes(path)); Equal(2,SaveService.Backups(path).Length);
        }));
        Test("corrupt destination restored from ES3",()=>WithSave(path=>
        {
            var service=new SaveService(); byte[] original=File.ReadAllBytes(path); string backup=service.Save(service.Load(path),5,6,7);
            File.WriteAllBytes(path,[1,2,3]); service.Restore(path,backup); Bytes(original,File.ReadAllBytes(path));
        }));
        Test("duplicate parent prevents write",()=>WithSave(path=>
        {
            File.WriteAllBytes(path,Encrypt(Encoding.UTF8.GetBytes(Save.Replace("\"PlayersMoney\":","\"PlayersMoney\":{},\"PlayersMoney\":"))));
            var original=File.ReadAllBytes(path); Error("MissingOrDuplicateField",()=>new SaveService().Load(path)); Bytes(original,File.ReadAllBytes(path));
        }));
        Test("duplicate value prevents write",()=>Error("MissingOrDuplicateField",()=>SaveService.Decode(Encrypt(Encoding.UTF8.GetBytes(Save.Replace("\"value\":1000","\"value\":1,\"value\":1000"))))));
        Test("syntax error separate from decrypt",()=>Error("Es3SyntaxFailed",()=>SaveService.Decode(Encrypt(Encoding.UTF8.GetBytes("{12:")))));
        Test("UTF8 error separate from decrypt",()=>Error("TextDecodeFailed",()=>SaveService.Decode(Encrypt([0xff,0xfe,0xff]))));
        Test("decryption error separate from parse",()=>Error("DecryptFailed",()=>SaveService.Decode(new byte[32])));
        Test("unsupported root separate from parse",()=>Error("ExpectedObject",()=>SaveService.Decode(Encrypt(Encoding.UTF8.GetBytes("[]")))));
        Test("read error diagnosed",()=>Error("ReadFailed",()=>new SaveService().Load(Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".txt"))));
        Test("stale snapshot leaves latest file intact",()=>WithSave(path=>
        {
            var service=new SaveService(); var snapshot=service.Load(path); byte[] changed=Encrypt(Encoding.UTF8.GetBytes(Save+" ")); File.WriteAllBytes(path,changed);
            Error("FileChanged",()=>service.Save(snapshot,5,6,7)); Bytes(changed,File.ReadAllBytes(path)); Equal(0,Directory.GetFiles(Path.GetDirectoryName(path)!,"*.tmp").Length);
        }));
        Test("locked replacement preserves original",()=>WithSave(path=>
        {
            var service=new SaveService(); var snapshot=service.Load(path); var original=File.ReadAllBytes(path);
            using(var locked=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)) Error("WriteFailed",()=>service.Save(snapshot,5,6,7));
            Bytes(original,File.ReadAllBytes(path)); Equal(0,Directory.GetFiles(Path.GetDirectoryName(path)!,"*.tmp").Length);
        }));
        Test("unwritable backup location preserves original",()=>WithSave(path=>
        {
            var service=new SaveService(); var snapshot=service.Load(path); byte[] original=File.ReadAllBytes(path);
            File.WriteAllText(SaveService.BackupDirectory(path),"blocking file"); Error("WriteFailed",()=>service.Save(snapshot,5,6,7)); Bytes(original,File.ReadAllBytes(path));
        }));
        Test("bad backup cannot overwrite destination",()=>WithSave(path=>
        {
            byte[] original=File.ReadAllBytes(path); string invalidBackup=Path.Combine(Path.GetDirectoryName(path)!,"bad.bak"); File.WriteAllBytes(invalidBackup,[1,2,3]);
            Throws<InvalidDataException>(()=>new SaveService().Restore(path,invalidBackup)); Bytes(original,File.ReadAllBytes(path));
        }));
        Test("200 deterministic preservation variations",()=>
        {
            var random=new Random(5301);
            for(int i=0;i<200;i++)
            {
                string ws=i%2==0?"\r\n\t":" "; string value=random.Next().ToString(System.Globalization.CultureInfo.InvariantCulture);
                string prefix="{"+ws+"\"unknown\":{12:1,\"12\":2,{\"low\":"+i+",\"high\":0}:[1.2000,1e+009,999999999999999999999999999]},"+ws+"\"target\":";
                string suffix=","+ws+"\"tail\":[\"\\u0410\",{\"dup\":1,\"dup\":2}]}"+ws;
                var e=new Es3TextEditor(Parse(prefix+"-1"+suffix)); e.SetInteger(int.Parse(value),"target"); Equal(prefix+value+suffix,e.Apply());
            }
        });
        Test("numeric versions 3.0.10 greater than 3.0.9",()=> {True(UpdateService.TryParseStableVersion("v3.0.10",out var a));True(UpdateService.TryParseStableVersion("3.0.9",out var b));True(a>b);});
        Test("version normalization",()=> {True(UpdateService.TryParseStableVersion("3.0.1",out var a));True(UpdateService.TryParseStableVersion("3.0.1.0",out var b));Equal(a,b);});
        foreach(string tag in new[]{"v3.1.0-beta","3.0.1+build","invalid","3.-1.0"," 3.0.1","3.0.9999999999999"}) Test("reject unstable or invalid " + tag,()=>True(!UpdateService.TryParseStableVersion(tag,out _)));
        Test("release metadata",()=> {var u=ReleaseInfo(Release()); Equal(new Version(3,0,10,0),u!.Version);Equal("Changes",u.Notes);});
        Test("prerelease ignored",()=>True(ReleaseInfo(Release().Replace("\"prerelease\":false","\"prerelease\":true"))==null));
        Test("draft ignored",()=>True(ReleaseInfo(Release().Replace("\"draft\":false","\"draft\":true"))==null));
        Test("older release ignored",()=>True(UpdateService.ParseRelease(Encoding.UTF8.GetBytes(Release()),new Version(4,0,0))==null));
        Test("equal release ignored",()=>True(UpdateService.ParseRelease(Encoding.UTF8.GetBytes(Release()),new Version(3,0,10))==null));
        foreach(string url in new[]{"http://github.com/stth12/PhasmoEditor/releases/tag/v4","https://evil.com/stth12/PhasmoEditor/releases/tag/v4","https://github.com/cnnrde/phasmoeditor/releases/tag/v4","https://github.com/stth12/PhasmoEditorEvil/releases/tag/v4","https://user@github.com/stth12/PhasmoEditor/releases/tag/v4","https://github.com/stth12/PhasmoEditor/releases/tag/v4?redirect=evil"}) Test("reject untrusted URL "+url,()=>True(!UpdateService.IsTrustedReleasePage(new Uri(url))));
        Test("offline handled",()=>True(Check(new Handler(_=>throw new HttpRequestException("Offline")))==null));
        foreach(var code in new[]{HttpStatusCode.Forbidden,HttpStatusCode.NotFound,HttpStatusCode.InternalServerError,(HttpStatusCode)429}) Test("HTTP "+code,()=>True(Check(new Handler(_=>new HttpResponseMessage(code)))==null));
        Test("timeout or cancellation handled",()=>True(Check(new Handler(_=>throw new TaskCanceledException()))==null));
        Test("malformed API response handled",()=>True(Check(new Handler(_=>Ok("{")))==null));
        Test("oversize response handled",()=>True(Check(new Handler(_=>Ok(new string(' ',262145))))==null));
        Test("request headers and notification only once",()=>
        {
            int requests=0; using var client=new HttpClient(new Handler(r=> {requests++;Equal(UpdateService.LatestReleaseApi,r.RequestUri!.AbsoluteUri);True(r.Headers.UserAgent.ToString().StartsWith("PhasmoEditor/"));return Ok(Release());}));
            var service=new UpdateService(client,new Version(3,0,1));True(service.CheckOnceAsync().GetAwaiter().GetResult()!=null);True(service.CheckOnceAsync().GetAwaiter().GetResult()==null);Equal(1,requests);
        });
        Test("asynchronous request cancellation",()=>
        {
            using var client=new HttpClient(new WaitingHandler()); using var cancel=new CancellationTokenSource(); var service=new UpdateService(client);
            Task<AvailableUpdate?> task=service.CheckOnceAsync(cancel.Token);True(!task.IsCompleted);cancel.Cancel();True(task.GetAwaiter().GetResult()==null);
        });
        Console.WriteLine($"PASS: {passed} ES3, safe save and update regression scenarios (including 200 preservation variations).");
    }
    private static Es3Document Parse(string s)=>Es3Document.Parse(s);
    private static void Test(string name,Action action) { try{action();passed++;Console.WriteLine("PASS "+name);}catch(Exception ex){throw new Exception("FAIL "+name,ex);} }
    private static void True(bool condition){if(!condition)throw new Exception("Assertion failed");}
    private static void Equal<T>(T a,T b){if(!EqualityComparer<T>.Default.Equals(a,b))throw new Exception($"Expected {a}; got {b}");}
    private static void Bytes(byte[] a,byte[] b)=>True(a.SequenceEqual(b));
    private static void Throws<T>(Action action) where T:Exception{try{action();}catch(T){return;}throw new Exception("Expected "+typeof(T).Name);}
    private static void Error(string key,Action action){try{action();}catch(Exception ex){Equal(key,ex.Data["MessageKey"] as string);return;}throw new Exception("Expected "+key);}
    private static void WithSave(Action<string> test)
    {
        string dir=Path.Combine(Path.GetTempPath(),"PhasmoEditor-regression-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        try{string path=Path.Combine(dir,"SaveFile.txt");File.WriteAllBytes(path,Encrypt(Encoding.UTF8.GetBytes(Save)));test(path);}finally{Directory.Delete(dir,true);}
    }
    private static byte[] Encrypt(byte[] plain)
    {
        byte[] iv=Enumerable.Range(0,16).Select(i=>(byte)i).ToArray();using var aes=Aes.Create();
        aes.Key=Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes("t36gref9u84y7f43g"),iv,100,HashAlgorithmName.SHA1,16);aes.IV=iv;
        using var output=new MemoryStream();output.Write(iv);
        using(var crypto=new CryptoStream(output,aes.CreateEncryptor(),CryptoStreamMode.Write,true))crypto.Write(plain);
        return output.ToArray();
    }
    private static string Release()=>"{\"tag_name\":\"v3.0.10\",\"draft\":false,\"prerelease\":false,\"html_url\":\"https://github.com/stth12/PhasmoEditor/releases/tag/v3.0.10\",\"body\":\"Changes\"}";
    private static AvailableUpdate? ReleaseInfo(string json)=>UpdateService.ParseRelease(Encoding.UTF8.GetBytes(json),new Version(3,0,1));
    private static HttpResponseMessage Ok(string text)=>new(HttpStatusCode.OK){Content=new StringContent(text)};
    private static AvailableUpdate? Check(Handler handler){using var client=new HttpClient(handler);return new UpdateService(client).CheckOnceAsync().GetAwaiter().GetResult();}
    private sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> respond):HttpMessageHandler
    {protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)=>Task.FromResult(respond(request));}
    private sealed class WaitingHandler:HttpMessageHandler
    {protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){await Task.Delay(Timeout.Infinite,token);return Ok(Release());}}
}
