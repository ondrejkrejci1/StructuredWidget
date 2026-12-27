using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace StructuredWidget;

/// <summary>
/// User-local preferences. Runtime paths and credentials are not distributed with the application.
/// </summary>
public sealed class Settings {
    public double Width {get;set;}=385;
    public double Height {get;set;}=680;
    public double? Left {get;set;}
    public double? Top {get;set;}
    public string Monitor {get;set;}="";
    public int IdleSeconds {get;set;}=20;
    public double IdleOpacity {get;set;}=.35;
    public int FadeMs {get;set;}=250;
    public int RefreshSeconds {get;set;}=30;
    public bool AutoScroll {get;set;}=true;
    public bool HideFullscreen {get;set;}=true;
    public bool Demo {get;set;}=false;
    public string ClientId {get;set;}="";
    public string RedirectUri {get;set;}="http://127.0.0.1:47835/oauth/callback";
    public string Scope {get;set;}="email";
    public bool StartWithWindows {get;set;}
}
/// <summary>
/// Represents a subtask as returned by the Structured MCP service.
/// </summary>
public sealed class Subtask {
    [JsonPropertyName("id")] public string Id {get;set;}="";
    [JsonPropertyName("title")] public string Title {get;set;}="";
    [JsonPropertyName("completed_at")] public string? CompletedAt {get;set;}
    [JsonIgnore] public bool Done => CompletedAt!=null;
}
/// <summary>
/// A normalized planner task, including recurrence identity and derived local times.
/// </summary>
public sealed class PlanTask {
    [JsonPropertyName("id")] public string? Id {get;set;}
    [JsonPropertyName("recurring_id")] public string? RecurringId {get;set;}
    [JsonPropertyName("day")] public string Day {get;set;}="";
    [JsonPropertyName("title")] public string Title {get;set;}="";
    [JsonPropertyName("note")] public string Note {get;set;}="";
    [JsonPropertyName("start_time")] public double? StartTime {get;set;}
    [JsonPropertyName("duration")] public int Duration {get;set;}
    [JsonPropertyName("is_all_day")] public bool AllDay {get;set;}
    [JsonPropertyName("is_hidden")] public bool Hidden {get;set;}
    [JsonPropertyName("is_in_inbox")] public bool Inbox {get;set;}
    [JsonPropertyName("color")] public string Color {get;set;}="#929BC0";
    [JsonPropertyName("symbol")] public string Symbol {get;set;}="";
    [JsonPropertyName("completed_at")] public string? CompletedAt {get;set;}
    [JsonPropertyName("subtasks")] public List<Subtask> Subtasks {get;set;}=new();
    [JsonPropertyName("sharing")] public JsonElement? Sharing {get;set;}
    [JsonIgnore] public bool Done => CompletedAt!=null;
    [JsonIgnore] public string Key => (RecurringId ?? Id ?? Title)+"|"+Day;
    [JsonIgnore] public bool Shared => Sharing is { ValueKind: JsonValueKind.Object };
    [JsonIgnore] public DateTime? Start => StartTime is double h && DateTime.TryParseExact(Day,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date) ? date.AddHours(h) : null;
    [JsonIgnore] public DateTime? End => Start?.AddMinutes(Duration);
    /// <summary>
    /// Determine whether the unfinished timed task is active at the supplied local time.
    /// </summary>
    public bool IsActive(DateTime now) => !Done && !AllDay && Start is DateTime s && End is DateTime e && s<=now && now<e;
    /// <summary>
    /// Return elapsed fraction of a timed task, clamped to the interval from zero to one.
    /// </summary>
    public double Progress(DateTime now) => Duration>0&&Start is DateTime s?Math.Clamp((now-s).TotalMinutes/Duration,0,1):0;
    public string TimeLabel => AllDay ? "Celý den" : Start is DateTime s ? (Duration>0 ? $"{s:HH:mm} – {End:HH:mm}" : $"{s:HH:mm}") : "Bez času";
    /// <summary>
    /// Build the mutation target without confusing a recurring occurrence with a standalone task.
    /// </summary>
    public Dictionary<string,object> Target() {
        if(!string.IsNullOrEmpty(RecurringId)) return new(){{"recurring_id",RecurringId},{"day",Day}};
        if(!string.IsNullOrEmpty(Id)) return new(){{"id",Id}};
        throw new InvalidOperationException("Aktivita nemá platný identifikátor.");
    }
}
/// <summary>
/// Snapshot of one selected day; this is also the format used for offline import and caching.
/// </summary>
public sealed class DaySnapshot {
    [JsonPropertyName("day")] public string Day {get;set;}="";
    [JsonPropertyName("tasks")] public List<PlanTask> Tasks {get;set;}=new();
    public DateTime FetchedAt {get;set;}
    /// <summary>
    /// Exclude hidden and inbox tasks, fill missing day values, and sort all-day and timed tasks.
    /// </summary>
    public void Normalize() {
        Tasks=Tasks.Where(t=>!t.Hidden&&!t.Inbox).ToList();
        foreach(var t in Tasks) { if(string.IsNullOrEmpty(t.Day)) t.Day=Day; t.Subtasks??=new(); }
        Tasks=Tasks.OrderBy(t=>t.AllDay?0:1).ThenBy(t=>t.StartTime??99).ThenBy(t=>t.Title).ToList();
    }
}
/// <summary>
/// Persist per-user settings, snapshots and protected credentials under Windows LocalApplicationData.
/// </summary>
public static class Store {
    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"StructuredWidget");
    public static readonly JsonSerializerOptions Json = new(){PropertyNameCaseInsensitive=true,WriteIndented=true};
    static string FilePath(string name)=>Path.Combine(Root,name);
    /// <summary>
    /// Replace a completed temporary JSON file rather than truncating an existing snapshot in place.
    /// </summary>
    public static void Write<T>(string name,T value) {
        Directory.CreateDirectory(Root); var p=FilePath(name); var tmp=p+".tmp";
        File.WriteAllText(tmp,JsonSerializer.Serialize(value,Json)); File.Move(tmp,p,true);
    }
    public static T? Read<T>(string name) {
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(FilePath(name)),Json); } catch { return default; }
    }
    public static Settings LoadSettings()=>Read<Settings>("settings.json")??new();
    public static void SaveSettings(Settings s)=>Write("settings.json",s);
    public static void SaveDay(DaySnapshot s) { if(DateOnly.TryParseExact(s.Day,"yyyy-MM-dd",out _)) Write("day-"+s.Day+".json",s); }
    public static DaySnapshot? LoadDay(string day)=>DateOnly.TryParseExact(day,"yyyy-MM-dd",out _)?Read<DaySnapshot>("day-"+day+".json"):null;
    public static void ClearCache() { if(Directory.Exists(Root)) foreach(var file in Directory.EnumerateFiles(Root,"day-*.json")) File.Delete(file); }
    /// <summary>
    /// Protect the serialized session using the current Windows user account and replace its file atomically.
    /// </summary>
    public static void SaveSecret<T>(string name,T value) { Directory.CreateDirectory(Root); var raw=JsonSerializer.SerializeToUtf8Bytes(value,Json); var p=FilePath(name); File.WriteAllBytes(p+".tmp",ProtectedData.Protect(raw,null,DataProtectionScope.CurrentUser)); File.Move(p+".tmp",p,true); }
    /// <summary>
    /// Return a decrypted session only when it is readable by the current Windows account.
    /// </summary>
    public static T? ReadSecret<T>(string name) { try{return JsonSerializer.Deserialize<T>(ProtectedData.Unprotect(File.ReadAllBytes(FilePath(name)),null,DataProtectionScope.CurrentUser),Json);}catch{return default;} }
    public static void Remove(string name){var p=FilePath(name);if(File.Exists(p))File.Delete(p);}
    /// <summary>
    /// Register or remove this executable in the current user startup registry key.
    /// </summary>
    public static void SetStartup(bool enabled) {
        using var key=Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if(enabled) key.SetValue("StructuredWidget","\""+Environment.ProcessPath+"\"");
        else key.DeleteValue("StructuredWidget",false);
    }
}
/// <summary>
/// Generate fictional local-only planner data without making any remote requests.
/// </summary>
public static class DemoPlanner {
    static readonly Dictionary<string,DaySnapshot> Days = new();
    public static DaySnapshot Get(string day) {
        if(Days.TryGetValue(day,out var existing)) return existing;
        var now=DateTime.Now;
        var d=new DaySnapshot{Day=day,FetchedAt=now,Tasks=new(){
            new(){Id="demo-1",Day=day,Title="Ranní rutina",StartTime=8,Duration=30,Color="#E3AE66",CompletedAt=day==now.ToString("yyyy-MM-dd")&&now.Hour>=9?now.ToString("O"):null},
            new(){Id="demo-2",Day=day,Title="Sportovní aktivita",StartTime=10,Duration=150,Color="#F18F77",Subtasks=new(){new(){Id="warmup",Title="Rozcvičení"},new(){Id="technique",Title="Procvičení techniky"}}},
            new(){Id="demo-3",Day=day,Title="Studium",StartTime=14,Duration=90,Color="#A796E8",Subtasks=new(){new(){Id="read",Title="Zopakovat teorii"},new(){Id="test",Title="Vypracovat test"}}},
            new(){Id="demo-4",Day=day,Title="Práce na projektu",StartTime=15.75,Duration=75,Color="#6EA8E8"},
            new(){Id="demo-5",Day=day,Title="Volný čas",StartTime=18,Duration=120,Color="#66C3A4"}
        }}; Days[day]=d; return d;
    }
}
