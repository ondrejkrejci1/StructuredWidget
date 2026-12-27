using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Windows;

namespace StructuredWidget;
/// <summary>
/// Application entry point and explicit offline diagnostic modes.
/// </summary>
public static class Program {
    /// <summary>
    /// Run diagnostics when requested; otherwise create a single-instance WPF application.
    /// </summary>
    [STAThread] public static int Main(string[] args) {
        if(Array.Exists(args,x=>x=="--self-test"))return Tests.Run();
        if(args.Length==2&&args[0]=="--ui-test"){try{var testApp=new Application();var testWindow=new MainWindow();testWindow.RenderTestImage(args[1]);return 0;}catch(Exception ex){Console.Error.WriteLine(ex);return 1;}}
        using var mutex=new Mutex(true,"Local\\StructuredWidget-Desktop",out bool first);
        if(!first){MessageBox.Show("Structured Widget už běží. Najdeš ho v oznamovací oblasti.","Structured Widget");return 0;}
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var window=new MainWindow();app.MainWindow=window;window.Show();
        return app.Run();
    }
}
/// <summary>
/// Lightweight deterministic tests for planner models and MCP response parsing without network calls.
/// </summary>
internal static class Tests {
    static void Assert(bool b,string text){if(!b)throw new Exception(text);}
    /// <summary>
    /// Return zero for a passing test sequence and a nonzero process code for failure.
    /// </summary>
    public static int Run(){
        try{
            var json="""{"day":"2026-12-23","tasks":[{"id":"a","title":"Test","start_time":10.5,"duration":90,"color":"#ABCDEF","subtasks":[{"id":"s","title":"Podúkol","completed_at":null}],"completed_at":null},{"id":"hidden","title":"Skrytý","is_hidden":true},{"recurring_id":"series","title":"Opakovaná","is_all_day":true,"completed_at":"2026-12-23"}]}""";
            var day=JsonSerializer.Deserialize<DaySnapshot>(json,Store.Json)!;day.Normalize();
            Assert(day.Tasks.Count==2,"Hidden filter");var t=day.Tasks[1];Assert(t.Start==new DateTime(2026,12,23,10,30,0),"Time conversion");Assert(t.IsActive(new DateTime(2026,12,23,11,0,0)),"Active");Assert(Math.Abs(t.Progress(new DateTime(2026,12,23,11,15,0))-.5)<.00001,"Progress");Assert(t.Target()["id"].Equals("a"),"Regular target");Assert(day.Tasks[0].Target()["recurring_id"].Equals("series"),"Recurring target");
            using var response=new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new StringContent("data: {\"jsonrpc\":\"2.0\",\"method\":\"notifications/message\"}\n\ndata: {\"jsonrpc\":\"2.0\",\"id\":2,\"result\":{\"ok\":true}}\n\n",Encoding.UTF8,"text/event-stream")};
            var rpc=StructuredClient.ReadRpcResponseAsync(response,2,CancellationToken.None).GetAwaiter().GetResult();Assert(rpc.GetProperty("result").GetProperty("ok").GetBoolean(),"MCP SSE parser");
            using var wrapped=JsonDocument.Parse("""{"content":[{"type":"text","text":"{\"day\":\"2026-12-23\",\"tasks\":[]}"}]}""");
            Assert(StructuredClient.Unwrap(wrapped.RootElement).GetProperty("day").GetString()=="2026-12-23","MCP tool response");
            Assert(DemoPlanner.Get("2026-12-23").Tasks.Count==5,"Demo data");
            Console.WriteLine("PASS: model, visibility, time, progress, recurrence, SSE, MCP response, demo");return 0;
        }catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}

