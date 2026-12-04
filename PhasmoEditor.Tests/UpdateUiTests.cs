using System.IO;
using System.Reflection;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using PhasmoEditor;
using PhasmoEditor.Core;

internal static class UpdateUiTests
{
    public static void Run(MainWindow window)
    {
        var field=typeof(MainWindow).GetField("availableUpdate",BindingFlags.NonPublic|BindingFlags.Instance)!;
        field.SetValue(window,new AvailableUpdate(new Version(3,0,1),new Version(3,0,10),"",new Uri("https://github.com/stth12/PhasmoEditor/releases/tag/v3.0.10")));
        var notice=(Border)window.FindName("UpdateNotice");
        notice.Visibility=Visibility.Visible;
        ((Button)window.FindName("RussianButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.DataBind);
        Assert(((TextBlock)window.FindName("UpdateVersions")).Text.Contains("Установлено: 3.0.1"),"Russian update versions");
        Assert(((TextBlock)window.FindName("UpdateNotes")).Text==window.Strings["UpdateNotesEmpty"],"Russian update fallback description");
        Assert(FindButtons(notice).Any(b=>b.Content?.ToString()=="Позже"),"Russian later button");
        ((Button)window.FindName("EnglishButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.DataBind);
        Assert(((TextBlock)window.FindName("UpdateVersions")).Text.Contains("Installed: 3.0.1"),"English update versions");
        Assert(FindButtons(notice).Any(b=>b.Content?.ToString()=="Download update  ↗"),"English download button");
        FindButtons(notice).Single(b=>b.Content?.ToString()=="Later").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(notice.Visibility==Visibility.Collapsed,"Later closes update without touching editor");
        field.SetValue(window,null);
        CheckOfflineStartup();
        Console.WriteLine("PASS: update notice EN/RU translations, versions, notes and Later action.");
    }
    private static void CheckOfflineStartup()
    {
        var handler=new OfflineHandler();
        using var client=new HttpClient(handler);
        var updates=new UpdateService(client);
        string settings=Path.Combine(Path.GetTempPath(),"PhasmoEditor-offline-"+Guid.NewGuid().ToString("N")+".json");
        var window=new MainWindow(settings,updates)
        {
            WindowStartupLocation=WindowStartupLocation.Manual, Left=-20000, Top=-20000,
            ShowActivated=false, ShowInTaskbar=false, Opacity=0
        };
        try
        {
            ((TextBox)window.FindName("MoneyInput")).Text="777";
            window.Show();
            var frame=new System.Windows.Threading.DispatcherFrame();
            var timer=new System.Windows.Threading.DispatcherTimer { Interval=TimeSpan.FromSeconds(1) };
            timer.Tick+=(_,_)=>frame.Continue=false;
            timer.Start();
            try { System.Windows.Threading.Dispatcher.PushFrame(frame); } finally { timer.Stop(); }
            Assert(handler.Requests==1,"Startup requests release metadata once");
            Assert(window.IsLoaded,"Window remains loaded with unavailable network");
            Assert(((TextBox)window.FindName("MoneyInput")).Text=="777","Offline update check preserves input");
            Assert(((TextBlock)window.FindName("Status")).Text==window.Strings["Welcome"],"Offline update error does not replace editor status");
            Assert(((Border)window.FindName("UpdateNotice")).Visibility==Visibility.Collapsed,"Offline startup does not show update notice");
            Console.WriteLine("PASS: real WPF startup with injected unavailable network remains usable.");
        }
        finally { window.Close(); if(File.Exists(settings))File.Delete(settings); }
    }
    private sealed class OfflineHandler:HttpMessageHandler
    {
        public int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Interlocked.Increment(ref Requests);
            throw new HttpRequestException("Simulated unavailable internet connection.");
        }
    }
    public static void ShowPreview(MainWindow window)
    {
        typeof(MainWindow).GetField("availableUpdate",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(window,
            new AvailableUpdate(new Version(3,0,1),new Version(3,0,10),"ES3 save compatibility improvements.\nУлучшена совместимость сохранений ES3.",new Uri("https://github.com/stth12/PhasmoEditor/releases/tag/v3.0.10")));
        typeof(MainWindow).GetMethod("RefreshUpdate",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(window,null);
        ((Border)window.FindName("UpdateNotice")).Visibility=Visibility.Visible;
    }
    private static IEnumerable<Button> FindButtons(DependencyObject parent)
    {
        foreach(object child in LogicalTreeHelper.GetChildren(parent))
        {
            if(child is Button button)yield return button;
            if(child is DependencyObject nested)foreach(var b in FindButtons(nested))yield return b;
        }
    }
    private static void Assert(bool value,string name){if(!value)throw new Exception(name);}
}
