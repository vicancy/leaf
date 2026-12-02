using Leaf.Core;

internal static class PageRenderingTests
{
    public static async Task Run()
    {
        int checks=0;
        void Check(bool value,string message){if(!value)throw new Exception(message);checks++;Console.WriteLine("PASS: "+message);}
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../"));
        using var pdf=new PdfDocument(Path.Combine(root,"native","Leaf.Tests","Fixtures","mixed-pages.pdf"));
        var original=pdf.Render(1,320);
        var pixels=pdf.Render(1,320,includeDetails:false);
        Check(original.Glyphs.Count>0&&pixels.Glyphs.Count==0&&pixels.Notes.Count==0,"Bitmap-only rendering omits text and annotation extraction");
        Check(original.Pixels.AsSpan().SequenceEqual(pixels.Pixels),"Bitmap-only rendering preserves every PDFium pixel");
        Check(string.Concat(pdf.Text(1).Select(g=>g.Text)).Contains("中文阅读测试"),"Chinese glyph extraction remains available independently");
        using var annotated=new PdfDocument(pdf.Export([new("review",1,9,"#EDC74C",2,[new(.1,.1,.2,.03)],[],"高亮")],[]));
        var full=annotated.Render(1,320);var bitmap=annotated.Render(1,320,includeDetails:false);
        Check(full.Notes.Count==1&&bitmap.Notes.Count==0&&full.Pixels.AsSpan().SequenceEqual(bitmap.Pixels),"Skipping metadata keeps visible PDF highlights intact");

        using var requests=new PageRenderRequests();
        var beforeFetch=requests.Register();requests.Cancel(beforeFetch);
        bool invoked=false,cancelled=false;
        try{await requests.Run(beforeFetch,_=>{invoked=true;return Task.FromResult(1);});}catch(OperationCanceledException){cancelled=true;}
        Check(cancelled&&!invoked,"Cancellation before the image fetch prevents native work");

        using var queue=new SemaphoreSlim(0,1);
        var pending=requests.Register();invoked=false;
        var work=requests.Run(pending,async token=>{await queue.WaitAsync(token);invoked=true;return pdf.Render(1,320,includeDetails:false);});
        requests.Cancel(pending);cancelled=false;
        try{await work;}catch(OperationCanceledException){cancelled=true;}
        Check(cancelled&&!invoked,"Cancellation reaches queued work before PDFium starts");

        var active=requests.Register();var tokenReady=new TaskCompletionSource<CancellationToken>();
        var waiting=requests.Run(active,async token=>{tokenReady.SetResult(token);await Task.Delay(Timeout.Infinite,token);return 0;});
        var activeToken=await tokenReady.Task;requests.CancelAll();
        try{await waiting;}catch(OperationCanceledException){}
        Check(activeToken.IsCancellationRequested,"Navigation cancels all requests from the old page");
        var fresh=requests.Register();var rendered=await requests.Run(fresh,_=>Task.FromResult(pdf.Render(1,320,includeDetails:false)));
        Check(rendered.Pixels.AsSpan().SequenceEqual(original.Pixels),"A new page can render after earlier requests are cancelled");
        requests.Cancel(fresh);
        Console.WriteLine($"Verified {checks} page rendering checks.");
    }
}
