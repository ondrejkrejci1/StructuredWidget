using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Forms=System.Windows.Forms;

namespace StructuredWidget;
/// <summary>
/// Windows-specific placement, shell visibility and monitor/DPI interop for the desktop widget.
/// </summary>
internal static class Desktop {
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int cx,int cy,uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd,int command);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd,out RectNative rect);
    [DllImport("user32.dll")] static extern int GetClassName(IntPtr hwnd,System.Text.StringBuilder str,int max);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd,int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd,int index,int value);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd,int msg,IntPtr wparam,IntPtr lparam);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
    [StructLayout(LayoutKind.Sequential)] struct RectNative{public int Left,Top,Right,Bottom;}
    public static IntPtr Handle(Window w)=>new WindowInteropHelper(w).Handle;
    /// <summary>
    /// Configure tool-window styling and avoid adding the widget to the ordinary taskbar.
    /// </summary>
    public static void Configure(Window w) {
        var h=Handle(w); const int GWL_EXSTYLE=-20;const int TOOLWINDOW=0x80;const int APPWINDOW=0x40000;
        SetWindowLong(h,GWL_EXSTYLE,(GetWindowLong(h,GWL_EXSTYLE)|TOOLWINDOW)&~APPWINDOW);Lower(w);
    }
    /// <summary>
    /// Move the widget below competing windows without changing its size or position.
    /// </summary>
    public static void Lower(Window w) { if(Handle(w)!=IntPtr.Zero)SetWindowPos(Handle(w),new IntPtr(1),0,0,0,0,0x0001|0x0002|0x0010); }
    public static void Resize(Window w) { ReleaseCapture();SendMessage(Handle(w),0x00A1,new IntPtr(17),IntPtr.Zero); }
    /// <summary>
    /// Restore the widget when the shell is foreground after a Show Desktop operation.
    /// </summary>
    public static void RestoreIfShellHidden(Window w) {
        var handle=Handle(w);if(handle==IntPtr.Zero||IsWindowVisible(handle))return;
        var foreground=GetForegroundWindow();var name=new System.Text.StringBuilder(256);GetClassName(foreground,name,256);
        if(name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd") {ShowWindow(handle,4);Lower(w);}
    }
    /// <summary>
    /// Detect a foreground window covering the same monitor; ignore ordinary shell windows.
    /// </summary>
    public static bool IsFullscreen(Window w) {
        var hwnd=GetForegroundWindow();if(hwnd==IntPtr.Zero||hwnd==Handle(w))return false;
        var name=new System.Text.StringBuilder(256);GetClassName(hwnd,name,256);
        if(name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")return false;
        if(!GetWindowRect(hwnd,out var r))return false;
        var screen=Forms.Screen.FromHandle(hwnd);
        var widgetScreen=Forms.Screen.FromHandle(Handle(w));if(screen.DeviceName!=widgetScreen.DeviceName)return false;
        var b=screen.Bounds;return r.Left<=b.Left+2&&r.Top<=b.Top+2&&r.Right>=b.Right-2&&r.Bottom>=b.Bottom-2;
    }
    /// <summary>
    /// Keep an existing visible position, otherwise choose the requested or primary monitor and size for its DPI.
    /// </summary>
    public static void Place(Window w,string monitor,bool force) {
        var h=Handle(w);var screen=Array.Find(Forms.Screen.AllScreens,s=>s.DeviceName==monitor)??Forms.Screen.PrimaryScreen;
        if(screen==null)return;
        if(!force&&GetWindowRect(h,out var r)) {
            var rect=new System.Drawing.Rectangle(r.Left,r.Top,r.Right-r.Left,r.Bottom-r.Top);
            foreach(var s in Forms.Screen.AllScreens){var intersection=System.Drawing.Rectangle.Intersect(rect,s.WorkingArea);if(intersection.Width>=100&&intersection.Height>=100)return;}
        }
        var a=screen.WorkingArea;var dpi=Math.Max(96,GetDpiForWindow(h));var width=(int)(w.Width*dpi/96);var height=(int)(w.Height*dpi/96);
        width=Math.Min(width,a.Width-20);height=Math.Min(height,a.Height-20);
        SetWindowPos(h,IntPtr.Zero,a.Right-width-24,a.Top+24,width,height,0x0004|0x0010);
    }
}

