using System.Text.Json;
using System.Text.RegularExpressions;

namespace Leaf.Core;

public sealed record WebTag(string Id,string Name,string Color,long Version=1);
public sealed record WebShelf(string Id,string Name,int Count=0,long Version=1);
public sealed record WebFilter(string Kind,string Value);
public sealed record WebQuery(string Query="",string Scope="all",string Folder="",string Shelf="",string Sort="recent",int Limit=200,List<WebFilter>? Filters=null,int Offset=0);
public sealed record WebBook(string Id,string Title,string Filename,string Folder,List<string> Tags,List<string> Shelves,int Page,int Pages,long LastOpened,bool Favorite,bool Finished,long Added,string Cover="sand",string Source="desktop",bool Missing=false,bool IsNew=false,bool Ignored=false,long MetadataVersion=1,string CoverVersion="");
public sealed record WebSnapshot(int Version,int Revision,List<WebBook> Books,List<WebShelf> Shelves,List<WebTag> Tags,int Total,object Counts,object Folders,List<string>? IgnoredFolders=null,string? EventCursor=null);
public sealed record WebBookEdit(string Id,List<string> Tags,List<string> Shelves,bool Favorite,bool Finished);
public sealed record WebPatch(int Revision,List<WebBookEdit> Books,List<WebTag>? Tags=null,List<WebShelf>? Shelves=null);

public sealed partial class Catalog
{
    public void InitializeWebCatalog()
    {
        if(Unified)return;
        lock(_gate)
        {
            Execute("CREATE TABLE IF NOT EXISTS ui_tags(id TEXT PRIMARY KEY,name TEXT UNIQUE COLLATE NOCASE,color TEXT NOT NULL);CREATE TABLE IF NOT EXISTS ui_shelves(id TEXT PRIMARY KEY,name TEXT UNIQUE COLLATE NOCASE);");
            foreach(var name in Strings("SELECT DISTINCT name FROM tags WHERE name NOT IN(SELECT name FROM ui_tags)"))
                Execute("INSERT OR IGNORE INTO ui_tags VALUES($id,$name,'#e9e1ce')",("$id",Guid.NewGuid().ToString("N")),("$name",name));
            foreach(var name in Strings("SELECT name FROM shelves WHERE name NOT IN(SELECT name FROM ui_shelves)"))
                Execute("INSERT OR IGNORE INTO ui_shelves VALUES($id,$name)",("$id",Guid.NewGuid().ToString("N")),("$name",name));
        }
    }
    List<WebTag> WebTags()
    {
        using var c=Command("SELECT id,name,color FROM ui_tags ORDER BY name");using var r=c.ExecuteReader();var tags=new List<WebTag>();
        while(r.Read())tags.Add(new(r.GetString(0),r.GetString(1),r.GetString(2)));return tags;
    }
    List<WebShelf> WebShelves()
    {
        using var c=Command("SELECT id,name,(SELECT COUNT(*) FROM book_shelves bs JOIN books b ON b.id=bs.book_id WHERE bs.name=s.name AND "+VisibleSql+") FROM ui_shelves s ORDER BY name");using var r=c.ExecuteReader();var shelves=new List<WebShelf>();
        while(r.Read())shelves.Add(new(r.GetString(0),r.GetString(1),r.GetInt32(2)));return shelves;
    }
    WebBook ToWebBook(Book book,List<WebShelf> shelves,List<WebTag> tags,bool ignored=false)=>new(book.Id,Path.GetFileNameWithoutExtension(book.Name),book.Name,book.Folder.Replace('\\','/'),tags.Where(t=>book.Tags.Contains(t.Name,StringComparer.OrdinalIgnoreCase)).Select(t=>t.Id).ToList(),shelves.Where(s=>book.Shelves.Contains(s.Name,StringComparer.OrdinalIgnoreCase)).Select(s=>s.Id).ToList(),book.Page,book.Pages,book.LastOpened,book.Favorite,book.Status=="finished",book.Discovered,Missing:book.Missing,IsNew:book.IsNew&&!ignored&&!book.Missing,Ignored:ignored,CoverVersion:$"{book.Size}:{book.Modified}");
    public WebBook WebGet(string id){if(Unified){lock(_gate)return UnifiedGet(id);}lock(_gate)return ToWebBook(Get(id),WebShelves(),WebTags(),IsIgnored(id));}
    int WebRevision=>int.TryParse(Setting("webRevision"),out var value)?value:0;
    public WebSnapshot WebSearch(WebQuery query)
    {
        if(Unified)return UnifiedSearch(query);
        lock(_gate)
        {
            var tags=WebTags();var shelves=WebShelves();var filters=query.Filters??[];
            string Resolve(string id,bool tag)=>id.Length==0?"":tag?tags.FirstOrDefault(t=>t.Id==id)?.Name??"\0missing":shelves.FirstOrDefault(s=>s.Id==id)?.Name??"\0missing";
            var found=Search(new(query.Query,query.Scope,Shelf:string.IsNullOrEmpty(query.Shelf)?null:Resolve(query.Shelf,false),Sort:query.Sort=="added"?"added":query.Sort=="title"?"name":"recent",Offset:Math.Max(0,query.Offset),Limit:Math.Clamp(query.Limit,1,200),Folder:string.IsNullOrEmpty(query.Folder)?null:query.Folder,
                Tags:filters.Where(f=>f.Kind=="tag").Select(f=>Resolve(f.Value,true)).ToList(),Shelves:filters.Where(f=>f.Kind=="shelf").Select(f=>Resolve(f.Value,false)).ToList(),Statuses:filters.Where(f=>f.Kind=="status").Select(f=>f.Value).ToList()));
            var stats=Stats();var folders=Folders().Select(folder=>new {path=folder.Path.Replace('\\','/'),count=folder.Count}).ToList();
            return new(2,WebRevision,found.Books.Select(b=>ToWebBook(b,shelves,tags,query.Scope=="ignored")).ToList(),shelves,tags,found.Total,new {total=stats.Total,recent=Convert.ToInt32(Scalar("SELECT COUNT(*) FROM books b WHERE last_opened>0 AND "+VisibleSql)),favorites=stats.Favorites,newCount=Convert.ToInt32(Scalar("SELECT COUNT(*) FROM books b WHERE is_new=1 AND missing=0 AND "+VisibleSql)),ignored=Convert.ToInt32(Scalar("SELECT COUNT(*) FROM books b WHERE recycled=0 AND "+IgnoredSql))},folders,IgnoredFolders().Select(path=>path.Replace('\\','/')).ToList());
        }
    }
    // Apply only edited records, never a page of search results as the entire library.
    // Tag renames/deletions include books outside the currently displayed page.
    public void WebCommit(WebPatch patch)
    {
        if(Unified)throw new Leaf.Shared.ProtocolException(Leaf.Shared.ErrorCode.Forbidden,"The legacy metadata writer is disabled.");
        lock(_gate)
        {
            if(patch.Revision!=WebRevision)throw new InvalidOperationException("The library changed. Refresh and try again.");
            using var tx=_db.BeginTransaction();
            if(patch.Tags is not null)
            {
                foreach(var old in WebTags())
                {
                    var updated=patch.Tags.FirstOrDefault(t=>t.Id==old.Id);
                    if(updated is null){Execute("DELETE FROM tags WHERE name=$name",("$name",old.Name));Execute("DELETE FROM ui_tags WHERE id=$id",("$id",old.Id));}
                    else if(updated.Name!=old.Name)Execute("UPDATE tags SET name=$new WHERE name=$old",("$new",updated.Name.Trim()),("$old",old.Name));
                }
                foreach(var tag in patch.Tags)
                {
                    CheckName(tag.Name);if(!Regex.IsMatch(tag.Color,"^#[0-9a-fA-F]{6}$"))throw new ArgumentException("Choose a valid tag color.");
                    Execute("INSERT INTO ui_tags VALUES($id,$name,$color) ON CONFLICT(id) DO UPDATE SET name=excluded.name,color=excluded.color",("$id",tag.Id),("$name",tag.Name.Trim()),("$color",tag.Color));
                }
            }
            if(patch.Shelves is not null)foreach(var shelf in patch.Shelves)
            {
                CheckName(shelf.Name);AddShelf(shelf.Name);
                Execute("INSERT INTO ui_shelves VALUES($id,$name) ON CONFLICT(id) DO UPDATE SET name=excluded.name",("$id",shelf.Id),("$name",shelf.Name.Trim()));
            }
            var shelves=WebShelves();var tags=WebTags();
            foreach(var book in patch.Books)
            {
                var existing=Get(book.Id);
                Execute("DELETE FROM tags WHERE book_id=$id;DELETE FROM book_shelves WHERE book_id=$id",("$id",book.Id));
                foreach(var id in book.Tags.Distinct()){var tag=tags.FirstOrDefault(t=>t.Id==id)??throw new ArgumentException("Tag no longer exists.");Execute("INSERT INTO tags VALUES($id,$name)",("$id",book.Id),("$name",tag.Name));}
                foreach(var id in book.Shelves.Distinct())
                {var shelf=shelves.FirstOrDefault(s=>s.Id==id)??throw new ArgumentException("Shelf no longer exists.");Execute("INSERT INTO book_shelves VALUES($id,$name)",("$id",book.Id),("$name",shelf.Name));}
                Execute("UPDATE books SET favorite=$favorite,status=$status WHERE id=$id",("$id",book.Id),("$favorite",book.Favorite?1:0),("$status",book.Finished?"finished":existing.LastOpened>0?"reading":"unread"));
            }
            SetSetting("webRevision",(WebRevision+1).ToString());tx.Commit();
        }
    }
    static void CheckName(string name)=>UnicodeText.Validate(name?.Trim()!,60,true);
}
