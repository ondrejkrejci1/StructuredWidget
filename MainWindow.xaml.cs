using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Forms=System.Windows.Forms;
using Drawing=System.Drawing;

namespace StructuredWidget;
/// <summary>
/// Orchestrate the WPF widget, system-tray lifecycle, local state and synchronized planner rendering.
/// </summary>
public partial class MainWindow : Window {
    readonly Settings settings=Store.LoadSettings();
    readonly StructuredClient client=new();
    readonly CancellationTokenSource lifetime=new();
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(1)};
    readonly DispatcherTimer geometryTimer=new(){Interval=TimeSpan.FromMilliseconds(500)};
    readonly HashSet<string> expanded=new();
    readonly CultureInfo cz=CultureInfo.GetCultureInfo("cs-CZ");
    readonly List<CardState> cards=new();
    DaySnapshot? snapshot;
    DateTime selected=DateTime.Today;
    DateTime lastInteraction=DateTime.Now;
    DateTime nextSync=DateTime.MinValue;
    DateTime lastToday=DateTime.Today;
    bool busy,online,quit,manuallyHidden,fullscreenHidden,faded,ready;
    string? activeKey;
    string? lastSignature;
    Forms.NotifyIcon? tray;
    SettingsDialog? dialog;
    sealed record CardState(PlanTask Task,Border Card,ProgressBar Progress,TextBlock Remaining,StackPanel Live);
    /// <summary>
    /// Initialize UI and wire desktop events; delay first synchronization until the window is loaded.
    /// </summary>
    public MainWindow() {
        InitializeComponent();
        Width=Math.Clamp(settings.Width,MinWidth,850);Height=Math.Clamp(settings.Height,MinHeight,1400);
        if(settings.Left is double l&&settings.Top is double t){Left=l;Top=t;}
        else{Left=SystemParameters.WorkArea.Right-Width-24;Top=SystemParameters.WorkArea.Top+24;}
        SourceInitialized+=(_,_)=>{Desktop.Configure(this);Desktop.Place(this,settings.Monitor,settings.Left==null||settings.Top==null);};
        Loaded+=async (_,_)=>{if(ready)return;ready=true;SetupTray();timer.Tick+=Tick;timer.Start();await LoadDay(true);};
        Deactivated+=(_,_)=>{if(dialog==null)Desktop.Lower(this);};
        PreviewMouseMove+=(_,_)=>Touch();PreviewMouseDown+=(_,_)=>Touch();MouseEnter+=(_,_)=>Touch();
        PrevButton.Click+=async (_,_)=>await Navigate(-1);
        NextButton.Click+=async (_,_)=>await Navigate(1);
        TodayButton.Click+=async (_,_)=>{if(busy)return;selected=DateTime.Today;activeKey=null;await LoadDay(true);};
        RefreshButton.Click+=async (_,_)=>await LoadDay(false);
        SettingsButton.Click+=async (_,_)=>await OpenSettings();
        DragArea.MouseLeftButtonDown+=(_,e)=>{if(e.OriginalSource is DependencyObject src&&(Ancestor<Button>(src)!=null))return;try{DragMove();SaveGeometry();}catch(InvalidOperationException){}};
        ResizeGrip.PreviewMouseLeftButtonDown+=(_,e)=>{e.Handled=true;Desktop.Resize(this);SaveGeometry();};
        geometryTimer.Tick+=(_,_)=>{geometryTimer.Stop();SaveGeometry();};
        SizeChanged+=(_,_)=>{if(ready){geometryTimer.Stop();geometryTimer.Start();}};
        LocationChanged+=(_,_)=>{if(ready){geometryTimer.Stop();geometryTimer.Start();}};
        Closing+=(_,e)=>{if(!quit){e.Cancel=true;manuallyHidden=true;Hide();}else{timer.Stop();geometryTimer.Stop();lifetime.Cancel();SaveGeometry();tray?.Dispose();client.Dispose();}};
    }
    static T? Ancestor<T>(DependencyObject obj) where T:DependencyObject {for(var current=obj;current!=null;current=VisualTreeHelper.GetParent(current))if(current is T t)return t;return null;}
    /// <summary>
    /// Persist finite normal-window coordinates so the widget can restore its last usable location.
    /// </summary>
    void SaveGeometry(){if(WindowState!=WindowState.Normal||!double.IsFinite(Left)||!double.IsFinite(Top))return;settings.Left=Left;settings.Top=Top;settings.Width=Width;settings.Height=Height;try{Store.SaveSettings(settings);}catch{}}
    /// <summary>
    /// Keep show, hide and shutdown controls accessible without a taskbar entry.
    /// </summary>
    void SetupTray(){
        tray=new Forms.NotifyIcon{Text="Structured Widget",Icon=Drawing.SystemIcons.Information,Visible=true};
        var menu=new Forms.ContextMenuStrip();
        menu.Items.Add("Zobrazit widget",null,(_,_)=>Dispatcher.Invoke(ShowWidget));
        menu.Items.Add("Skrýt widget",null,(_,_)=>Dispatcher.Invoke(()=>{manuallyHidden=true;Hide();}));
        menu.Items.Add("Přejít na dnešek",null,(_,_)=>Dispatcher.InvokeAsync(async()=>{ShowWidget();if(!busy){selected=DateTime.Today;await LoadDay(true);}}));
        menu.Items.Add("Nastavení",null,(_,_)=>Dispatcher.InvokeAsync(async()=>{ShowWidget();Activate();await OpenSettings();}));
        menu.Items.Add("Ukončit",null,(_,_)=>Dispatcher.Invoke(()=>{quit=true;Close();Application.Current.Shutdown();}));
        tray.ContextMenuStrip=menu;tray.DoubleClick+=(_,_)=>Dispatcher.Invoke(ShowWidget);
    }
    void ShowWidget(){manuallyHidden=false;fullscreenHidden=false;Show();WindowState=WindowState.Normal;Desktop.Place(this,settings.Monitor,false);Touch();Desktop.Lower(this);}
    void Touch(){lastInteraction=DateTime.Now;if(faded)Fade(false);}
    void Fade(bool dim){if(faded==dim)return;faded=dim;BeginAnimation(OpacityProperty,new DoubleAnimation(dim?Math.Clamp(settings.IdleOpacity,.1,1):1,TimeSpan.FromMilliseconds(Math.Clamp(settings.FadeMs,0,2000))));}
    /// <summary>
    /// Process visibility transitions, date rollover, progress indicators and periodic synchronization.
    /// </summary>
    async void Tick(object? sender,EventArgs e) {
        var now=DateTime.Now;ClockText.Text=now.ToString("HH:mm");
        if(dialog==null&&!busy&&!IsMouseOver&&now-lastInteraction>=TimeSpan.FromSeconds(Math.Max(2,settings.IdleSeconds)))Fade(true);
        var fullscreen=settings.HideFullscreen&&dialog==null&&Desktop.IsFullscreen(this);
        if(fullscreen&&!fullscreenHidden&&!manuallyHidden){fullscreenHidden=true;Hide();}
        else if(!fullscreen&&fullscreenHidden){fullscreenHidden=false;if(!manuallyHidden){Show();Desktop.Lower(this);}}
        if(WindowState==WindowState.Minimized&&!manuallyHidden&&!fullscreenHidden){WindowState=WindowState.Normal;Desktop.Lower(this);}
        if(!manuallyHidden&&!fullscreenHidden&&dialog==null)Desktop.RestoreIfShellHidden(this);
        if(now.Date!=lastToday&&!busy){if(selected==lastToday)selected=now.Date;lastToday=now.Date;activeKey=null;await LoadDay(true);}
        UpdateActive(now);
        if(!busy&&client.HasSession&&!settings.Demo&&now>=nextSync)await LoadDay(false);
    }
    string DateKey=>selected.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
    void UpdateHeader(){
        DateText.Text=selected.ToString("ddd d. MMMM",cz);
        TodayButton.Content=selected==DateTime.Today?"DNES":selected==DateTime.Today.AddDays(1)?"ZÍTRA · PŘEJÍT NA DNES":selected==DateTime.Today.AddDays(-1)?"VČERA · PŘEJÍT NA DNES":"PŘEJÍT NA DNES";
        ClockText.Text=DateTime.Now.ToString("HH:mm");
    }
    async Task Navigate(int delta){if(busy)return;try{selected=selected.AddDays(delta);}catch{return;}activeKey=null;await LoadDay(true);}
    void SetBusy(bool value){busy=value;PrevButton.IsEnabled=NextButton.IsEnabled=TodayButton.IsEnabled=RefreshButton.IsEnabled=SettingsButton.IsEnabled=!value;foreach(var card in cards)card.Card.IsEnabled=!value;}
    void Status(string title,string details,string color){StatusText.Text=title;StatusDetail.Text=details;StatusDot.Fill=Brush(color);StatusText.ToolTip=details;}
    /// <summary>
    /// Load demo data, a confirmed remote day or a local cached snapshot; never enable offline writes.
    /// </summary>
    async Task LoadDay(bool navigation) {
        if(busy)return;
        SetBusy(true);UpdateHeader();var key=DateKey;
        if(navigation){snapshot=null;lastSignature=null;cards.Clear();TaskList.Children.Clear();PlanScroll.ScrollToTop();}
        try {
            if(settings.Demo){online=false;snapshot=DemoPlanner.Get(key);Status("Ukázkový režim","Ukázky nejsou skutečné úkoly. Připoj Structured v nastavení.","#E2B55D");}
            else if(client.HasSession){
                Status("Synchronizace…","Načítám denní plán.","#E2B55D");
                try{
                    snapshot=await client.GetDay(key,lifetime.Token);Store.SaveDay(snapshot);online=true;
                    Status("Synchronizováno",$"Poslední aktualizace {snapshot.FetchedAt:HH:mm:ss}","#82D2AB");
                }catch(Exception ex) when(!lifetime.IsCancellationRequested){
                    online=false;snapshot=Store.LoadDay(key);Status("Offline / nelze synchronizovat",snapshot==null?Short(ex.Message):$"Uloženo {snapshot.FetchedAt:g}. {Short(ex.Message)}","#E2B55D");
                }
            }else{online=false;snapshot=Store.LoadDay(key);Status("Structured nepřipojeno",snapshot==null?"Přihlas se v nastavení.":"Zobrazuji poslední uložený plán.","#E2B55D");}
            Render();
        }finally{nextSync=DateTime.Now.AddSeconds(Math.Clamp(settings.RefreshSeconds,15,600));SetBusy(false);}
    }
    static string Short(string s)=>s.Length>220?s[..220]+"…":s;
    static SolidColorBrush Brush(string? color) {
        try{if(color!=null){var value=color.Trim();if(value.Length==6&&value.All(Uri.IsHexDigit))value="#"+value;return new((Color)ColorConverter.ConvertFromString(value));}}catch{}
        return new(Color.FromRgb(146,155,192));
    }
    static TextBlock Text(string text,double size=13,string color="#F1F4FA",bool bold=false)=>new(){Text=text,FontSize=size,Foreground=Brush(color),FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,TextWrapping=TextWrapping.Wrap};
    /// <summary>
    /// Update only changed task content where possible, retaining scroll position and current progress.
    /// </summary>
    void Render(bool force=false) {
        var signature=snapshot==null?"missing":snapshot.Day+JsonSerializer.Serialize(snapshot.Tasks,Store.Json)+(settings.Demo||online);
        if(!force&&signature==lastSignature){UpdateActive(DateTime.Now);return;}
        lastSignature=signature;
        var offset=PlanScroll.VerticalOffset;TaskList.Children.Clear();cards.Clear();var tasks=snapshot?.Tasks??new List<PlanTask>();
        CountText.Text=$"{tasks.Count} aktivit";
        var complete=tasks.Count(t=>t.Done);var percent=tasks.Count==0?0:100d*complete/tasks.Count;
        CompletionText.Text=$"Splněno {complete} z {tasks.Count}";PercentText.Text=$"{percent:0} %";DailyProgress.Value=percent;
        if(snapshot==null||tasks.Count==0){
            var blank=new StackPanel{Margin=new Thickness(9,52,9,20)};
            blank.Children.Add(Text(snapshot==null?"Připoj svůj denní plán":"Volný den",18,"#F4F5FA",true));
            var explanation=Text(snapshot==null?"Přihlas se do Structured nebo si vyzkoušej widget nanečisto.":"Na tento den nejsou naplánované žádné aktivity.",13,"#AAB4C8");explanation.Margin=new Thickness(0,7,0,18);blank.Children.Add(explanation);
            if(snapshot==null){var connect=new Button{Content="Připojit Structured",Margin=new Thickness(0,0,0,8),Background=Brush("#554F82")};connect.Click+=async(_,_)=>await OpenSettings();blank.Children.Add(connect);
                var demo=new Button{Content="Vyzkoušet ukázku"};demo.Click+=async(_,_)=>{if(!busy){settings.Demo=true;Store.SaveSettings(settings);await LoadDay(true);}};blank.Children.Add(demo);}
            TaskList.Children.Add(blank);
        }
        foreach(var task in tasks)TaskList.Children.Add(CreateCard(task));
        PlanScroll.UpdateLayout();PlanScroll.ScrollToVerticalOffset(offset);UpdateActive(DateTime.Now);
    }
    /// <summary>
    /// Render task details and wire explicit completion actions for tasks and subtasks.
    /// </summary>
    Border CreateCard(PlanTask t) {
        var color=Brush(t.Color);var card=new Border{Background=Brush(t.Done?"#1D2730":"#242D3D"),BorderBrush=Brush("#344054"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(12),Margin=new Thickness(0,0,0,8),Padding=new Thickness(0)};
        var grid=new Grid();grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(4)});grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});grid.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var strip=new Border{Background=color,CornerRadius=new CornerRadius(2),Margin=new Thickness(0,9,0,9),Opacity=t.Done?.55:1};grid.Children.Add(strip);
        var content=new StackPanel{Margin=new Thickness(11,10,7,10)};Grid.SetColumn(content,1);grid.Children.Add(content);
        content.Children.Add(Text(t.TimeLabel,11,"#AAB4C8"));
        var name=Text(t.Title,15,t.Done?"#8C9AAF":"#F3F4FA",true);name.Margin=new Thickness(0,4,0,0);if(t.Done)name.TextDecorations=TextDecorations.Strikethrough;content.Children.Add(name);
        var live=new StackPanel{Visibility=Visibility.Collapsed,Margin=new Thickness(0,8,0,2)};
        var progress=new ProgressBar{Foreground=color,Height=4};live.Children.Add(progress);
        var remaining=Text("",11,"#B9C1D3");remaining.Margin=new Thickness(0,4,0,0);live.Children.Add(remaining);content.Children.Add(live);
        if(t.Subtasks.Count>0||!string.IsNullOrWhiteSpace(t.Note)){
            var more=new Button{Background=Brush("#273243"),Foreground=Brush("#BAC5D9"),Content=(expanded.Contains(t.Key)?"▾":"▸")+"  "+(t.Subtasks.Count>0?$"{t.Subtasks.Count(x=>x.Done)}/{t.Subtasks.Count} podúkolů":"Poznámka"),HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,8,0,0),FontSize=11,Padding=new Thickness(7,3,7,3)};
            content.Children.Add(more);
            var details=new StackPanel{Visibility=expanded.Contains(t.Key)?Visibility.Visible:Visibility.Collapsed,Margin=new Thickness(0,9,0,0)};
            if(!string.IsNullOrWhiteSpace(t.Note)){var note=Text(t.Note,12,"#BAC5D9");note.Margin=new Thickness(0,0,0,7);details.Children.Add(note);}
            foreach(var sub in t.Subtasks){
                var subcheck=new CheckBox{IsChecked=sub.Done,Content=Text(sub.Title,12,sub.Done?"#8C9AAF":"#DCE2ED"),IsEnabled=online||settings.Demo,Margin=new Thickness(0,3,0,5),VerticalContentAlignment=VerticalAlignment.Center};
                subcheck.Click+=async(_,_)=>await Edit(t,sub,subcheck.IsChecked==true);
                details.Children.Add(subcheck);
            }
            content.Children.Add(details);
            more.Click+=(_,_)=>{if(expanded.Remove(t.Key)){details.Visibility=Visibility.Collapsed;}else{expanded.Add(t.Key);details.Visibility=Visibility.Visible;}more.Content=(expanded.Contains(t.Key)?"▾":"▸")+"  "+(t.Subtasks.Count>0?$"{t.Subtasks.Count(x=>x.Done)}/{t.Subtasks.Count} podúkolů":"Poznámka");};
        }
        var check=new CheckBox{IsChecked=t.Done,IsEnabled=online||settings.Demo,ToolTip=online||settings.Demo?"Změnit stav aktivity":"Offline: stav nelze změnit",Margin=new Thickness(0,14,10,0),VerticalAlignment=VerticalAlignment.Top};
        check.Click+=async(_,_)=>await Edit(t,null,check.IsChecked==true);
        Grid.SetColumn(check,2);grid.Children.Add(check);card.Child=grid;cards.Add(new(t,card,progress,remaining,live));return card;
    }
    /// <summary>
    /// Send a single mutation when online and reconcile the displayed result against the server state.
    /// </summary>
    async Task Edit(PlanTask t,Subtask? sub,bool done){
        if(busy||(!online&&!settings.Demo)){Render(true);return;}
        if(t.Shared&&!settings.Demo&&MessageBox.Show(this,"Tato aktivita je sdílená. Změna se projeví i u ostatních účastníků. Pokračovat?","Sdílená aktivita",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes){Render(true);return;}
        if(settings.Demo){if(sub==null)t.CompletedAt=done?DateTime.Now.ToString("O"):null;else sub.CompletedAt=done?DateTime.Now.ToString("O"):null;Render(true);return;}
        SetBusy(true);string? error=null;
        try{if(sub==null)await client.SetDone(t,done,lifetime.Token);else await client.SetSubtask(t,sub,done,lifetime.Token);}
        catch(Exception ex){error=Short(ex.Message);}
        finally{SetBusy(false);}
        // Never retry a write; always read the authoritative server state.
        await LoadDay(false);
        var actual=snapshot?.Tasks.FirstOrDefault(x=>x.Key==t.Key);
        var confirmed=online&&actual!=null&&(sub==null?actual.Done==done:actual.Subtasks.Any(x=>x.Id==sub.Id&&x.Done==done));
        if(!confirmed||error!=null)Status(confirmed?"Stav ověřen po chybě":"Změnu se nepodařilo potvrdit",error??"Obnov plán před dalším pokusem.","#E2B55D");
        Render(true);
    }
    /// <summary>
    /// Track in-progress tasks and auto-scroll only when appropriate for the user interaction state.
    /// </summary>
    void UpdateActive(DateTime now) {
        CardState? active=null;
        foreach(var c in cards){
            var isActive=c.Task.IsActive(now);c.Live.Visibility=isActive?Visibility.Visible:Visibility.Collapsed;
            c.Card.BorderBrush=Brush(isActive?c.Task.Color:"#344054");
            if(isActive){
                active??=c;c.Progress.Value=c.Task.Progress(now)*100;
                var mins=Math.Max(0,(int)Math.Ceiling((c.Task.End!.Value-now).TotalMinutes));
                c.Remaining.Text=$"Probíhá · {mins} min do konce";
            }
        }
        if(active!=null&&settings.AutoScroll&&!IsMouseOver&&activeKey!=active.Task.Key){activeKey=active.Task.Key;active.Card.BringIntoView();}
        else if(active==null)activeKey=null;
    }
    /// <summary>
    /// Write a local screenshot of a deterministic synthetic demo, not a connected user plan.
    /// </summary>
    internal void RenderTestImage(string path){
        settings.Demo=true;selected=DateTime.Today;snapshot=DemoPlanner.Get(DateKey);
        UpdateHeader();Status("Ukázkový režim","Ukázkové aktivity · bez přístupu ke Structured","#E2B55D");Render(true);
        var size=new Size(385,680);
        Frame.Measure(size);Frame.Arrange(new Rect(size));Frame.UpdateLayout();
        var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap(385,680,96,96,PixelFormats.Pbgra32);
        bitmap.Render(Frame);
        var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var stream=System.IO.File.Create(path);encoder.Save(stream);
    }
    /// <summary>
    /// Show the configuration UI and dispatch explicit connection, import and disconnect requests.
    /// </summary>
    async Task OpenSettings(){
        if(busy||dialog!=null)return;
        Touch();dialog=new SettingsDialog(settings,client.HasSession){Owner=this};
        var ok=dialog.ShowDialog();var action=dialog.Action;var move=dialog.MonitorChanged;dialog=null;
        if(ok!=true)return;
        try{Store.SaveSettings(settings);Store.SetStartup(settings.StartWithWindows);}catch(Exception ex){MessageBox.Show(this,Short(ex.Message),"Nastavení",MessageBoxButton.OK,MessageBoxImage.Warning);}
        if(move)Desktop.Place(this,settings.Monitor,true);
        if(action=="import"){
            var picker=new Microsoft.Win32.OpenFileDialog{Title="Vyber JSON denního plánu",Filter="JSON soubory (*.json)|*.json"};
            if(picker.ShowDialog(this)==true){
                try{
                    var raw=System.IO.File.ReadAllText(picker.FileName);
                    using var doc=JsonDocument.Parse(raw);
                    if(!doc.RootElement.TryGetProperty("tasks",out var taskArray)||taskArray.ValueKind!=JsonValueKind.Array)throw new InvalidOperationException("JSON musí obsahovat pole tasks.");
                    var imported=doc.RootElement.Deserialize<DaySnapshot>(Store.Json)??throw new InvalidOperationException("Neplatný plán.");
                    if(!DateTime.TryParseExact(imported.Day,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date))throw new InvalidOperationException("JSON musí obsahovat platné datum day.");
                    imported.Normalize();if(imported.FetchedAt==default)imported.FetchedAt=DateTime.Now;
                    Store.SaveDay(imported);settings.Demo=false;Store.SaveSettings(settings);selected=date;await LoadDay(true);
                }catch(Exception ex){MessageBox.Show(this,Short(ex.Message),"Import plánu",MessageBoxButton.OK,MessageBoxImage.Warning);}
            }
            return;
        }
        if(action=="logout"){client.SignOut();online=false;settings.Demo=false;Store.SaveSettings(settings);await LoadDay(true);return;}
        if(action=="login"){
            SetBusy(true);settings.Demo=false;Store.SaveSettings(settings);Status("Přihlašování…","Dokonči přihlášení do Structured v prohlížeči.","#E2B55D");
            try{await client.Login(settings,lifetime.Token);}
            catch(Exception ex){MessageBox.Show(this,Short(ex.Message),"Připojení Structured",MessageBoxButton.OK,MessageBoxImage.Warning);}
            finally{SetBusy(false);}
        }
        await LoadDay(true);
    }
}




