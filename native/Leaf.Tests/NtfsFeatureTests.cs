using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Leaf.Core;

internal static class NtfsFeatureTests
{
    static byte[] Block(params (ulong Id,ulong Parent,string Name,uint Attributes,uint Reason)[] records)
    {
        using var buffer=new MemoryStream();buffer.Write(new byte[8]);
        foreach(var r in records)
        {
            var name=Encoding.Unicode.GetBytes(r.Name);int length=(60+name.Length+7)&~7;var data=new byte[length];
            BinaryPrimitives.WriteUInt32LittleEndian(data,(uint)length);BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4),2);
            BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(8),r.Id);BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(16),r.Parent);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(40),r.Reason);BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(52),r.Attributes);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(56),(ushort)name.Length);BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(58),60);name.CopyTo(data,60);buffer.Write(data);
        }
        return buffer.ToArray();
    }
    public static async Task Run()
    {
        int checks=0;var clock=Stopwatch.StartNew();
        void Check(bool value,string name){if(!value)throw new Exception("FAIL: "+name);checks++;Console.WriteLine("PASS: "+name);}
        var map=new NtfsMap("C:\\",11,5,22,100);
        map.ApplyBlock(Block((9,8,"中文.PDF",0,0),(10,8,"notes.txt",0,0),(8,5,"Books",0x10,0),(12,13,"other.pdf",0,0),(13,5,"Books-other",0x10,0)),true);
        Check(map.Nodes.Count==4&&map.Pdfs().Single(p=>p.Path.Contains("中文")).Path=="C:\\Books\\中文.PDF","MFT parent references resolve Chinese PDFs without touching their paths");
        Check(map.Pdfs().All(p=>p.Identity.StartsWith("000000000000000b:")),"Volume identity and NTFS file IDs provide stable catalog keys");
        map.Changes.Clear();map.ApplyBlock(Block((8,5,"Library",0x10,0x2000)),false);
        Check(map.Pdfs().Any(p=>p.Path=="C:\\Library\\中文.PDF"),"A directory rename relocates descendant PDFs through parent IDs");
        map.ApplyBlock(Block((9,8,"中文.PDF",0,0x1000)),false);
        Check(map.Pdfs().Any(p=>p.Path=="C:\\Library\\中文.PDF"),"Rename-old records cannot revert a newer filename");
        map.ApplyBlock(Block((9,8,"renamed.pdf",0,0x2000)),false);
        Check(map.Pdfs().Any(p=>p.Path=="C:\\Library\\renamed.pdf"),"USN rename-new updates filenames without directory enumeration");
        map.ApplyBlock(Block((9,8,"renamed.txt",0,0x2000)),false);
        Check(!map.Nodes.ContainsKey(9),"A PDF renamed to another extension leaves the PDF index");
        map.ApplyBlock(Block((20,8,"new.pdf",0,0x100),(21,999,"orphan.pdf",0,0x100)),false);
        Check(map.Pdfs().Count==2,"New PDFs are included and unresolved parents cannot produce invented paths");
        map.ApplyBlock(Block((8,5,"Library",0x10,0x200)),false);
        Check(map.Pdfs().Count==1,"Deleting a directory removes its inaccessible descendants from results");
        map.ApplyBlock(Block((40,41,"cycle",0x10,0),(41,40,"cycle",0x10,0),(42,40,"cycle.pdf",0,0)),false);
        Check(map.Pdfs().Count==1,"Broken parent cycles terminate without fabricated file locations");
        var bad=Block((50,5,"bad.pdf",0,0));BinaryPrimitives.WriteUInt16LittleEndian(bad.AsSpan(8+58),ushort.MaxValue);
        bool rejected=false;try{map.ApplyBlock(bad,true);}catch(InvalidDataException){rejected=true;}
        Check(rejected,"Malformed native filename bounds are rejected");
        Check(!NtfsVolume.NeedsFullIndex(11,22,120,11,22,100,200)&&NtfsVolume.NeedsFullIndex(11,22,99,11,22,100,200)&&NtfsVolume.NeedsFullIndex(11,22,120,11,23,100,200),"Journal continuity chooses incremental updates and detects wrap or reset");

        var area=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../.qa/ntfs",Guid.NewGuid().ToString("N")));Directory.CreateDirectory(area);
        var store=new NtfsCache(Path.Combine(area,"cache"));map.Cursor=150;store.Save(map,true);
        var loaded=store.Load("C:\\")!;
        Check(loaded.Cursor==150&&loaded.Pdfs().SequenceEqual(map.Pdfs()),"The real SQLite metadata cache restores paths and the journal cursor");
        loaded.ApplyBlock(Block((12,13,"changed.pdf",0,0x2000)),false);loaded.Cursor=180;store.Save(loaded,false);
        Check(store.Load("C:\\")!.Pdfs().Single().Path=="C:\\Books-other\\changed.pdf","Incremental cache writes retain unchanged directory records");

        using(var catalog=new Catalog(Path.Combine(area,"library.db")))
        {
            string folder=Path.Combine(area,"Books");
            Directory.CreateDirectory(folder);
            string path=Path.Combine(folder,"中文.pdf");
            File.Copy(Path.Combine(SharedLibraryFixtures.Repository,"native","Leaf.Tests","Fixtures","long-document.pdf"),path);
            string volume=Path.GetPathRoot(area)!;
            var a=new IndexedPdf(path,"stable-id",0);
            var b=new IndexedPdf(Path.Combine(area,"outside.pdf"),"other-id",0);
            File.Copy(path,b.Path);
            catalog.ApplyNtfsIndex(volume,[a,b],[folder],[]);
            var book=catalog.Get(catalog.WebSearch(new()).Books.Single().Id);
            Check(book.Path==a.Path,"Index scopes respect folder boundaries");
            catalog.SetMetadata(book.Id,["中文"],["周末"],"reading",true);catalog.SetPage(book.Id,8);
            var renamed=a with{Path=Path.Combine(folder,"renamed.pdf")};File.Move(path,renamed.Path);
            catalog.ApplyNtfsIndex(volume,[renamed],[folder],[]);
            Check(catalog.Get(book.Id).Path==renamed.Path&&catalog.Get(book.Id).Page==8&&catalog.Get(book.Id).Tags.SequenceEqual(["中文"]),"File identity preserves reading progress and tags across moves");
            File.Delete(renamed.Path);catalog.ApplyNtfsIndex(volume,[],[folder],[]);
            Check(catalog.Get(book.Id).Missing&&catalog.Get(book.Id).Shelves.SequenceEqual(["周末"]),"Deletion marks books missing without erasing organization");
            using var index=new IndexService(catalog,"C:\\Books");IndexProgress? status=null;index.Progress+=p=>status=p;
            await index.ScanAsync();
            Check(!index.Connected&&!index.Running&&status?.Error?.Contains("permission")==true,"Without permission the app stops at cached data and reports the requirement");
            catalog.AddRoot("C:\\Books");
            Check(LibraryNavigation.DiscoveryRoots(catalog,["C:\\"]).SequenceEqual(["C:\\"]),"Whole-computer scope absorbs nested included folders");
            catalog.SetSetting("discoveryScope","folders");
            Check(LibraryNavigation.DiscoveryRoots(catalog,["C:\\"]).SequenceEqual(["C:\\Books"]),"Custom scopes filter the metadata index");
            LibraryNavigation.SaveSidebar(catalog,false);Check(!LibraryNavigation.SidebarVisible(catalog),"The library sidebar preference remains persistent");
            var launch=LaunchOptions.Parse(["--scan-root",area,"C:\\Books\\中文.pdf"]);
            Check(launch.PdfPath=="C:\\Books\\中文.pdf"&&launch.ScanRoot==area,"Direct open and scoped indexing keep Unicode paths");
        }
        Console.WriteLine($"Verified {checks} NTFS checks in {clock.ElapsedMilliseconds} ms. No real volume or directory tree was read.");
    }
    public static void Probe()
    {
        try{using var volume=new NtfsVolume("C:\\");Console.WriteLine($"NTFS metadata access available. Journal cursor: {volume.NextUsn}.");}
        catch(Win32Exception e){Console.WriteLine($"NTFS access unavailable: Windows error {e.NativeErrorCode}. {e.Message}");}
    }
}
