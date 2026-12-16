using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Reflection;

sealed class ReportTest : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        var url=request.RequestUri.AbsoluteUri;
        var status=url.Contains("Switcher3way") ? HttpStatusCode.Forbidden : HttpStatusCode.OK;
        string body=url.Contains("FlaUI") ? "{\"tag_name\":\"v5.0.0\"}" :
            url.Contains("Hunspell") ? "{\"tag_name\":\"8.0.0\"}" :
            url.Contains("OopsLayout") ? "[{\"sha\":\"b3c97ed4b1d2a21b0fe48363e5cc45aa87016a3b\"}]" : "{}";
        return Task.FromResult(new HttpResponseMessage(status) { Content=new StringContent(body) });
    }

    static int Main(string[] args)
    {
        try {
            var type=Assembly.LoadFrom(args[0]).GetType("SourceReport");
            using(var client=new HttpClient(new ReportTest())) {
                var task=(Task)type.GetMethod("Sources",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{client});
                task.Wait();
                var rows=(Array)task.GetType().GetProperty("Result").GetValue(task,null);
                Func<int,string,bool> flag=(i,key)=>(bool)rows.GetValue(i).GetType().GetField(key).GetValue(rows.GetValue(i));
                if(rows.Length!=8 || !flag(0,"Failed") || !flag(3,"Changed") || flag(3,"Failed") ||
                   flag(4,"Changed") || flag(4,"Failed") || flag(5,"Changed") || flag(5,"Failed") ||
                   !flag(6,"Failed") || !flag(7,"Failed")) throw new Exception("Report regression");
                Console.WriteLine("PASS source report: HTTP failure, malformed data, versions and commits");
                return 0;
            }
        } catch(Exception e) {Console.Error.WriteLine(e);return 1;}
    }
}
