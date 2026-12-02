using Leaf.Core;
using Leaf.Shared;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Windowing;
using Microsoft.UI.Input;
using Microsoft.Web.WebView2.Core;
using System.Text.Json;
using System.Reflection;
using Windows.Storage.Pickers;

namespace Leaf.App;

internal sealed class WebShellWindow:Window
{
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web){PropertyNameCaseInsensitive=true};
    const string Origin="https://leaf.local";
    readonly WebView2 _web=new();readonly Grid _root=new();DaemonClient? _client;readonly LaunchOptions _options;
    bool _closed,_pickingFile;long _navigation;readonly DevelopmentInterface? _development;
    readonly PerformanceProbe? _performance;
    readonly SemaphoreSlim _connectionGate=new(1,1);
    readonly PageRenderRequests _pageRenders=new();
    public WebShellWindow(string[] args)
    {
        _options=LaunchOptions.Parse(args);Title=_options.Development?"Leaf · Development":"Leaf";
        if(_options.Development)
        {
            var source=typeof(WebShellWindow).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a=>a.Key=="LeafSourceDirectory")?.Value;
            if(source is null)throw new InvalidOperationException("Run development mode from source with npm run dev:native.");
            _development=new(source,Path.Combine(AppContext.BaseDirectory,"web"));
            _development.Changed+=paths=>DispatcherQueue.TryEnqueue(()=>Post(new {@event="development-changed",paths}));
        }
        var data=_options.DataDirectory??_options.DefaultDataDirectory;Directory.CreateDirectory(data);
        _performance=PerformanceProbe.Create(_options);_performance?.Mark("window-created");
        _root.Children.Add(_web);Content=_root;ExtendsContentIntoTitleBar=true;AppWindow.TitleBar.PreferredHeightOption=TitleBarHeightOption.Tall;
        AppWindow.TitleBar.ButtonBackgroundColor=Microsoft.UI.Colors.Transparent;AppWindow.TitleBar.ButtonInactiveBackgroundColor=Microsoft.UI.Colors.Transparent;AppWindow.TitleBar.ButtonForegroundColor=Microsoft.UI.Colors.Black;
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1420,940));if(AppWindow.Presenter is OverlappedPresenter presenter){presenter.PreferredMinimumWidth=700;presenter.PreferredMinimumHeight=480;}
        _root.Loaded+=async(_,_)=>{try{await Initialize();}catch(Exception error){Program.Log(error.ToString());await Message(error.Message);}};
        Closed+=(_,_)=>{_closed=true;_pageRenders.Dispose();_development?.Dispose();_web.Close();_=DisposeAfterIndex();};
    }
    async Task DisposeAfterIndex(){try{if(_client is not null)await _client.DisposeAsync();}catch(Exception error){Program.Log(error.Message);}}
    async Task Initialize()
    {
        if(_web.CoreWebView2 is not null)return;
        await Connect();
        _performance?.Mark("catalog-ready",daemonPid:_client!.Welcome.ProcessId);
        var environment=await CoreWebView2Environment.CreateWithOptionsAsync(null,Path.Combine((_options.DataDirectory??_options.DefaultDataDirectory),"WebView2"),new CoreWebView2EnvironmentOptions());await _web.EnsureCoreWebView2Async(environment);
        var core=_web.CoreWebView2!;
        if(_performance is not null){_performance.Mark("webview-ready");await core.AddScriptToExecuteOnDocumentCreatedAsync(PerformanceProbe.Script);}
        core.Settings.AreDevToolsEnabled=_development is not null;core.Settings.IsStatusBarEnabled=false;core.Settings.AreDefaultContextMenusEnabled=false;core.Settings.IsZoomControlEnabled=false;
        if(_development is not null)
        {
            await core.CallDevToolsProtocolMethodAsync("Network.enable","{}");
            await core.CallDevToolsProtocolMethodAsync("Network.setCacheDisabled","{\"cacheDisabled\":true}");
        }
        core.NavigationStarting+=(_,e)=>{if(!e.Uri.StartsWith(Origin+"/",StringComparison.OrdinalIgnoreCase))e.Cancel=true;else{_navigation++;_pageRenders.CancelAll();}};
        core.NewWindowRequested+=(_,e)=>e.Handled=true;
        core.WebMessageReceived+=Receive;
        // Folder mappings bypass WebResourceRequested, including dynamic PDF images.
        // Serve the whole origin here so assets and rendering share the same request path.
        core.AddWebResourceRequestedFilter(Origin+"/*",CoreWebView2WebResourceContext.All);core.WebResourceRequested+=Resource;
        _web.Source=new Uri(Origin+"/index.html");
    }
    void Post(object value){if(!_closed)_web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(value,Json));}
    async Task Connect()
    {
        await _connectionGate.WaitAsync();
        try
        {
            if(_client?.Connected==true)return;
            if(_client is not null)await _client.DisposeAsync();
            _client=await DaemonClient.Connect(_options.DataDirectory??_options.DefaultDataDirectory,Path.Combine(AppContext.BaseDirectory,"daemon","Leaf.Service.exe"),Environment.ProcessPath!,_options.ScanRoot);
            _client.Event+=message=>DispatcherQueue.TryEnqueue(()=>Post(message));
        }
        finally{_connectionGate.Release();}
    }
    async void Receive(object? sender,CoreWebView2WebMessageReceivedEventArgs e)
    {
        if(!e.Source.StartsWith(Origin+"/",StringComparison.OrdinalIgnoreCase))return;
        int id=0;var source=e.Source;var navigation=_navigation;
        try
        {
            using var request=JsonDocument.Parse(e.WebMessageAsJson);var message=request.RootElement;id=message.GetProperty("id").GetInt32();string method=message.GetProperty("method").GetString()!;var p=message.GetProperty("params").Clone();
            var value=await Handle(method,p);if(!_closed&&navigation==_navigation&&_web.CoreWebView2?.Source==source)Post(new {id,ok=true,value});
        }
        catch(Exception error){if(_closed)return;Program.Log(error.Message);if(navigation==_navigation&&_web.CoreWebView2?.Source==source)Post(new {id,ok=false,error=error.Message,code=(error as ProtocolException)?.Code.ToString(),details=(error as ProtocolException)?.Details});}
    }
    async Task<object?> Handle(string method,JsonElement p)
    {
        // These local messages must not wait behind a library reconnect or render.
        if(method=="pdf.prepare-render")return _pageRenders.Register();
        if(method=="pdf.cancel-render"){_pageRenders.Cancel(p.GetProperty("request").GetString()!);return true;}
        if(method is not("window.regions" or "diagnostic.performance" or "file.pick" or "cleanup.pick-folder"))await Connect();
        string Text(string key)=>p.GetProperty(key).GetString()!;
        switch(method)
        {
            case "diagnostic.performance" when _performance is not null:
                var stage=Text("stage");if(stage is "library-presented" or "pdf-presented")_performance.Mark(stage,_web.CoreWebView2!.Environment.GetProcessInfos().Select(info=>(int)info.ProcessId),_client!.Welcome.ProcessId);return true;
            case "library.init":return await _client!.Call(method,new {pdfPath=_options.PdfPath,development=_development is not null});
            case "file.pick":
                if(_pickingFile)return null;
                _pickingFile=true;
                try
                {
                    // Show the desktop picker before any library reconnect work.
                    var selected=await Pick();if(selected is null)return null;
                    await Connect();return await _client!.Call("file.open",new {path=selected});
                }
                finally{_pickingFile=false;}
            case "cleanup.pick-folder":
                if(_pickingFile)return null;
                _pickingFile=true;
                try{return await Pick(true);}
                finally{_pickingFile=false;}
            case "settings.add-folder":
                var folder=await Pick(true);return await _client!.Call(method,new {path=folder,excluded=p.GetProperty("excluded").GetBoolean()});
            case "pdf.save-copy":
                var picker=new FileSavePicker{SuggestedFileName=Path.GetFileNameWithoutExtension(Text("filename"))+" - annotated"};picker.FileTypeChoices.Add("PDF",new List<string>{".pdf"});WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(this));var target=await picker.PickSaveFileAsync();
                return target is null?null:await _client!.Call(method,new {session=Text("session"),marks=p.GetProperty("marks"),target=target.Path});
            case "window.regions":
                var scale=_root.XamlRoot?.RasterizationScale??1;var height=p.GetProperty("height").GetDouble();
                var regions=p.GetProperty("rects").EnumerateArray().Select(rect=>new Windows.Graphics.RectInt32((int)(rect.GetProperty("x").GetDouble()*scale),(int)(rect.GetProperty("y").GetDouble()*scale),(int)Math.Ceiling(rect.GetProperty("width").GetDouble()*scale),(int)Math.Ceiling(rect.GetProperty("height").GetDouble()*scale))).ToArray();
                var input=InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
                input.SetRegionRects(NonClientRegionKind.Caption,[new(0,0,(int)(_root.ActualWidth*scale),(int)(height*scale))]);input.SetRegionRects(NonClientRegionKind.Passthrough,regions);return new{captionInset=AppWindow.TitleBar.RightInset/scale};
            default:
                var result=await _client!.Call(method,p);
                return result is byte[] bytes?(method=="library.cover"?"data:image/bmp;base64,":"")+Convert.ToBase64String(bytes):result;
        }
    }
    async void Resource(CoreWebView2 sender,CoreWebView2WebResourceRequestedEventArgs e)
    {
        if(!e.Request.Uri.StartsWith(Origin+"/",StringComparison.OrdinalIgnoreCase))return;
        var deferral=e.GetDeferral();
        try
        {
            var uri=new Uri(e.Request.Uri);
            if(uri.AbsolutePath.StartsWith("/render/",StringComparison.Ordinal))
            {
                var parts=uri.AbsolutePath.Split('/',StringSplitOptions.RemoveEmptyEntries);
                if(parts.Length is not(4 or 5)||!int.TryParse(parts[2],out var page)||!int.TryParse(parts[3],out var width))throw new ArgumentException("Invalid page request.");
                Task<object?> Render(CancellationToken token)=>_client!.Call("pdf.render",new {session=parts[1],page,width},token);
                var bytes=(byte[])(await (parts.Length==5?_pageRenders.Run(parts[4],Render):Render(CancellationToken.None)))!;
                e.Response=sender.Environment.CreateWebResourceResponse(new MemoryStream(bytes).AsRandomAccessStream(),200,"OK","Content-Type: image/bmp\r\nCache-Control: no-store");
            }
            else
            {
                var path=_development is not null&&uri.AbsolutePath.StartsWith("/vendor/",StringComparison.Ordinal)
                    ?_development.ResolveDependency(uri)
                    :WebResourceFiles.Resolve(uri,_development?.SourceDirectory??Path.Combine(AppContext.BaseDirectory,"web"));
                if(path is null){e.Response=sender.Environment.CreateWebResourceResponse(new MemoryStream().AsRandomAccessStream(),404,"Not Found","");return;}
                var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                e.Response=sender.Environment.CreateWebResourceResponse(stream.AsRandomAccessStream(),200,"OK","Content-Type: "+WebResourceFiles.ContentType(path)+"\r\nCache-Control: no-store");
            }
        }
        catch(OperationCanceledException){if(!_closed)e.Response=sender.Environment.CreateWebResourceResponse(new MemoryStream().AsRandomAccessStream(),499,"Cancelled","");}
        catch(Exception error){if(_closed)return;Program.Log("Web resource "+new Uri(e.Request.Uri).AbsolutePath+": "+error);e.Response=sender.Environment.CreateWebResourceResponse(new MemoryStream().AsRandomAccessStream(),500,"Internal Server Error","");}
        finally{deferral.Complete();}
    }
    async Task<string?> Pick(bool folder=false)
    {
        var handle=WinRT.Interop.WindowNative.GetWindowHandle(this);
        if(folder){var picker=new FolderPicker();picker.FileTypeFilter.Add("*");WinRT.Interop.InitializeWithWindow.Initialize(picker,handle);return(await picker.PickSingleFolderAsync())?.Path;}
        var file=new Microsoft.Windows.Storage.Pickers.FileOpenPicker(AppWindow.Id);file.FileTypeFilter.Add(".pdf");return(await file.PickSingleFileAsync())?.Path;
    }
    async Task Message(string message)=>await new ContentDialog{Title="Leaf",Content=message,CloseButtonText="OK",XamlRoot=_root.XamlRoot}.ShowAsync();
}
