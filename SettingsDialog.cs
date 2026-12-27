using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Forms=System.Windows.Forms;

namespace StructuredWidget;
/// <summary>
/// Collect, validate and apply preferences while keeping OAuth and planner operations in the main window.
/// </summary>
public sealed class SettingsDialog : Window {
    readonly Settings settings;
    readonly ComboBox monitors;
    readonly TextBox idle,fade,opacity,refresh,clientId,redirect,scope;
    readonly CheckBox startup,autoScroll,dnd,demo;
    public string Action {get;private set;}="";
    public bool MonitorChanged {get;private set;}
    /// <summary>
    /// Construct display and synchronization sections with optional advanced OAuth configuration.
    /// </summary>
    public SettingsDialog(Settings s,bool connected){
        settings=s;Title="Structured Widget – nastavení";Width=510;Height=690;MinWidth=420;MinHeight=420;WindowStartupLocation=WindowStartupLocation.CenterOwner;Background=Brush("#161D29");Foreground=Brush("#EAF0F9");FontFamily=new FontFamily("Segoe UI");
        var root=new DockPanel{Margin=new Thickness(22)};Content=root;
        var footer=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,12,0,0)};
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        footer.Children.Add(Button("Zrušit",(_,_)=>{DialogResult=false;}));
        footer.Children.Add(Button("Uložit",(_,_)=>Commit(""),true));
        var scroll=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto};root.Children.Add(scroll);
        var content=new StackPanel();scroll.Content=content;
        content.Children.Add(Label("Nastavení",25,true));content.Children.Add(Label("Widget na pracovní ploše",13,false,"#AEB7CC"));
        Section(content,"Zobrazení");
        monitors=new ComboBox{Margin=new Thickness(0,4,0,10)};
        foreach(var monitor in Forms.Screen.AllScreens)monitors.Items.Add(monitor.DeviceName);
        monitors.SelectedItem=Forms.Screen.AllScreens.Any(x=>x.DeviceName==s.Monitor)?s.Monitor:Forms.Screen.PrimaryScreen?.DeviceName;
        Add(content,"Monitor",monitors);
        idle=Box(s.IdleSeconds.ToString());Add(content,"Doba neaktivity (sekundy, 2–600)",idle);
        opacity=Box((s.IdleOpacity*100).ToString("0",CultureInfo.InvariantCulture));Add(content,"Neaktivní neprůhlednost (10–100 %)",opacity);
        fade=Box(s.FadeMs.ToString());Add(content,"Délka animace (0–2000 ms)",fade);
        autoScroll=Check("Automaticky posunout na aktuální aktivitu",s.AutoScroll);content.Children.Add(autoScroll);
        dnd=Check("Skrýt při aplikaci na celé obrazovce",s.HideFullscreen);content.Children.Add(dnd);
        startup=Check("Spustit automaticky při přihlášení do Windows",s.StartWithWindows);content.Children.Add(startup);
        Section(content,"Synchronizace");
        refresh=Box(s.RefreshSeconds.ToString());Add(content,"Interval aktualizace (15–600 s)",refresh);
        demo=Check("Ukázkový režim (bez skutečných úkolů)",s.Demo);content.Children.Add(demo);
        content.Children.Add(Label(connected?"Přihlašovací údaje uloženy lokálně.":"Přihlašování do Structured Cloud přes prohlížeč.",12,false,"#AEB7CC"));
        var actions=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,5,0,6)};
        actions.Children.Add(Button(connected?"Připojit znovu":"Připojit Structured",(_,_)=>Commit("login"),true));
        if(connected)actions.Children.Add(Button("Odpojit",(_,_)=>{if(MessageBox.Show(this,"Odstranit přihlášení a místní kopie denních plánů?","Odpojení",MessageBoxButton.YesNo)==MessageBoxResult.Yes)Commit("logout");}));
        content.Children.Add(actions);
        var import=Button("Importovat JSON denního plánu",(_,_)=>Commit("import"));import.HorizontalAlignment=HorizontalAlignment.Left;content.Children.Add(import);
        var advanced=new Expander{Header="Pokročilé OAuth nastavení",Foreground=Brush("#BCC8DF"),Margin=new Thickness(0,8,0,0)};
        var details=new StackPanel{Margin=new Thickness(0,6,0,0)};advanced.Content=details;content.Children.Add(advanced);
        details.Children.Add(Label("Pokud Structured nepodporuje automatickou registraci, vyžádej si vlastní Client ID. Nepoužívej ID jiných aplikací.",12,false,"#AEB7CC"));
        clientId=Box(s.ClientId);Add(details,"Vlastní Client ID (volitelné)",clientId);
        redirect=Box(s.RedirectUri);Add(details,"Registrovaná loopback Redirect URI",redirect);
        scope=Box(s.Scope);Add(details,"OAuth scope",scope);
    }
    static SolidColorBrush Brush(string color)=>new((Color)ColorConverter.ConvertFromString(color));
    static TextBlock Label(string text,double size=12,bool bold=false,string color="#F1F4FA")=>new(){Text=text,TextWrapping=TextWrapping.Wrap,FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,Foreground=Brush(color),Margin=new Thickness(0,3,0,3)};
    static void Section(StackPanel p,string name){var separator=new Border{Height=1,Background=Brush("#3A465F"),Margin=new Thickness(0,15,0,9)};p.Children.Add(separator);p.Children.Add(Label(name,17,true));}
    static void Add(StackPanel p,string title,FrameworkElement input){p.Children.Add(Label(title));p.Children.Add(input);}
    static TextBox Box(string text)=>new(){Text=text,Padding=new Thickness(8,6,8,6),Margin=new Thickness(0,3,5,9),Background=Brush("#253044"),Foreground=Brush("#F1F4FA"),BorderBrush=Brush("#4A5872"),FontSize=13};
    static CheckBox Check(string label,bool value)=>new(){Content=label,IsChecked=value,Foreground=Brush("#E2E9F7"),Margin=new Thickness(0,7,0,7)};
    static Button Button(string label,RoutedEventHandler handler,bool primary=false){var b=new Button{Content=label,Padding=new Thickness(11,7,11,7),Margin=new Thickness(0,2,7,2),Background=Brush(primary?"#57538C":"#334056"),Foreground=Brush("#F1F4FA"),BorderThickness=new Thickness(0),Cursor=System.Windows.Input.Cursors.Hand};b.Click+=handler;return b;}
    bool Number(TextBox input,int lo,int hi,out int result)=>int.TryParse(input.Text,out result)&&result>=lo&&result<=hi;
    /// <summary>
    /// Validate numeric bounds and commit only accepted settings; report the selected action to the caller.
    /// </summary>
    void Commit(string action){
        if(!Number(idle,2,600,out int id)||!Number(opacity,10,100,out int op)||!Number(fade,0,2000,out int f)||!Number(refresh,15,600,out int r)){
            MessageBox.Show(this,"Zkontroluj rozsahy číselných hodnot.","Neplatné nastavení");return;
        }
        var mon=monitors.SelectedItem?.ToString()??"";
        MonitorChanged=mon!=settings.Monitor;settings.Monitor=mon;
        settings.IdleSeconds=id;settings.IdleOpacity=op/100d;settings.FadeMs=f;settings.RefreshSeconds=r;
        settings.AutoScroll=autoScroll.IsChecked==true;settings.HideFullscreen=dnd.IsChecked==true;settings.StartWithWindows=startup.IsChecked==true;settings.Demo=demo.IsChecked==true;
        settings.ClientId=clientId.Text.Trim();settings.RedirectUri=redirect.Text.Trim();settings.Scope=scope.Text.Trim();
        Action=action;DialogResult=true;
    }
}

