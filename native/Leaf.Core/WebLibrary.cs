using Leaf.Shared;

namespace Leaf.Core;

public sealed record WebTag(string Id,string Name,string Color,long Version=1);
public sealed record WebShelf(string Id,string Name,int Count=0,long Version=1);
public sealed record WebFilter(string Kind,string Value);
public sealed record WebQuery(string Query="",string Scope="all",string Folder="",string Shelf="",string Sort="recent",int Limit=200,List<WebFilter>? Filters=null,int Offset=0);
public sealed record WebBook(string Id,string Title,string Filename,string Folder,List<string> Tags,List<string> Shelves,int Page,int Pages,long LastOpened,bool Favorite,bool Finished,long Added,string Cover="sand",string Source="desktop",bool Missing=false,bool IsNew=false,bool Ignored=false,long MetadataVersion=1,string CoverVersion="");
public sealed record WebSnapshot(int Version,int Revision,List<WebBook> Books,List<WebShelf> Shelves,List<WebTag> Tags,int Total,object Counts,object Folders,List<string>? IgnoredFolders=null,string? EventCursor=null);

public sealed partial class Catalog
{
    public WebSnapshot WebSearch(WebQuery query)
    {
        lock(_gate)
        {
            using var tx=_db.BeginTransaction(deferred:true);
            var terms=LibrarySearch.Terms(query.Query).ToArray();
            if(terms.Length>0)RefreshSearchProjection();
            var tags=new List<WebTag>();using(var q=Command("SELECT id,name,color_rgb,version FROM tags ORDER BY name"))using(var r=q.ExecuteReader())while(r.Read())tags.Add(new(r.GetString(0),r.GetString(1),"#"+r.GetInt32(2).ToString("x6"),r.GetInt64(3)));
            var shelves=new List<WebShelf>();using(var q=Command("SELECT s.id,s.name,count(d.id),s.version FROM shelves s LEFT JOIN document_shelves m ON m.shelf_id=s.id LEFT JOIN documents d ON d.id=m.document_id AND d.deleted_at IS NULL AND d.ignored=0 GROUP BY s.id ORDER BY s.name"))using(var r=q.ExecuteReader())while(r.Read())shelves.Add(new(r.GetString(0),r.GetString(1),r.GetInt32(2),r.GetInt64(3)));
            var where=new List<string>{"b.recycled=0",query.Scope=="ignored"?"b.ignored=1":"b.ignored=0"};var args=new List<(string,object?)>();
            if(query.Scope=="new")where.Add("b.is_new=1 AND b.missing=0");if(query.Scope=="recent")where.Add("b.last_opened>0");if(query.Scope=="favorites")where.Add("b.favorite=1");if(query.Scope=="missing")where.Add("b.missing=1");
            if(query.Scope is "reading" or "finished" or "unread"){where.Add("b.status=$scope");args.Add(("$scope",query.Scope));}
            foreach(string token in terms)
            {
                string key="$q"+args.Count;args.Add((key,LibrarySearch.Pattern(token)));where.Add($"search.text LIKE {key} ESCAPE '!'");
            }
            if(!string.IsNullOrEmpty(query.Folder)){var folder=FolderScope(query.Folder);where.Add("EXISTS(SELECT 1 FROM document_locations l WHERE l.document_id=b.id AND l.retired_at IS NULL AND "+FolderMatchSql.Replace("b.folder","l.folder")+")");args.Add(("$folder",folder.Folder));args.Add(("$prefix",folder.Prefix));}
            if(!string.IsNullOrEmpty(query.Shelf)){where.Add("EXISTS(SELECT 1 FROM document_shelves m WHERE m.document_id=b.id AND m.shelf_id=$shelf)");args.Add(("$shelf",query.Shelf));}
            foreach(var group in (query.Filters??[]).GroupBy(f=>f.Kind))
            {
                if(group.Key is not("tag" or "shelf" or "status"))throw new ProtocolException(ErrorCode.InvalidRequest,"Unknown library filter.");var parts=new List<string>();
                foreach(var filter in group){string key="$f"+args.Count;args.Add((key,filter.Value));if(group.Key=="status"){parts.Add("b.status="+key);continue;}string table=group.Key=="tag"?"document_tags":"document_shelves";parts.Add(filter.Value.Length==0?"NOT EXISTS(SELECT 1 FROM "+table+" m WHERE m.document_id=b.id)":"EXISTS(SELECT 1 FROM "+table+" m WHERE m.document_id=b.id AND m."+group.Key+"_id="+key+")");}
                where.Add("("+string.Join(" OR ",parts)+")");
            }
            string from=" FROM books b JOIN documents d ON d.id=b.id"+(terms.Length>0?" JOIN library_search_documents search ON search.document_id=b.id":"")+" WHERE "+string.Join(" AND ",where);int total=Convert.ToInt32(Scalar("SELECT count(*)"+from,args.ToArray()));
            string sort=query.Sort switch{"title"=>"d.title COLLATE NOCASE,b.id","added"=>"d.added_at DESC,b.id",_=>"b.last_opened DESC,b.modified DESC,b.id"};
            var values=new List<(WebBook Book,long Version)>();using(var q=Command("SELECT b.id,d.title,b.name,b.folder,b.page,b.pages,b.last_opened,b.favorite,b.status,b.discovered,b.missing,b.is_new,b.ignored,d.metadata_version,d.current_revision_id,b.size,b.modified"+from+" ORDER BY "+sort+" LIMIT $limit OFFSET $offset",args.Concat(new (string,object?)[]{("$limit",Math.Clamp(query.Limit,1,200)),("$offset",Math.Max(0,query.Offset))}).ToArray()))using(var r=q.ExecuteReader())while(r.Read())values.Add((new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3).Replace('\\','/'),[],[],r.GetInt32(4),r.GetInt32(5),r.GetInt64(6),r.GetInt32(7)!=0,r.GetString(8)=="finished",r.GetInt64(9),Missing:r.GetInt32(10)!=0,IsNew:r.GetInt32(11)!=0,Ignored:r.GetInt32(12)!=0,MetadataVersion:r.GetInt64(13),CoverVersion:$"{(r.IsDBNull(14)?"":r.GetString(14))}:{r.GetInt64(15)}:{r.GetInt64(16)}"),r.GetInt64(13)));
            var byId=values.ToDictionary(x=>x.Book.Id,x=>x.Book);if(byId.Count>0)
            {
                var parameters=byId.Keys.Select((id,i)=>("$id"+i,(object?)id)).ToArray();string ids=string.Join(',',parameters.Select(p=>p.Item1));
                using(var q=Command("SELECT m.document_id,t.id FROM document_tags m JOIN tags t ON t.id=m.tag_id WHERE m.document_id IN("+ids+") ORDER BY t.name",parameters))using(var r=q.ExecuteReader())while(r.Read())byId[r.GetString(0)].Tags.Add(r.GetString(1));
                using(var q=Command("SELECT document_id,shelf_id FROM document_shelves WHERE document_id IN("+ids+") ORDER BY shelf_id",parameters))using(var r=q.ExecuteReader())while(r.Read())byId[r.GetString(0)].Shelves.Add(r.GetString(1));
            }
            object counts;using(var q=Command("SELECT count(*),COALESCE(sum(last_opened>0 AND ignored=0),0),COALESCE(sum(favorite=1 AND ignored=0),0),COALESCE(sum(is_new=1 AND missing=0 AND ignored=0),0),COALESCE(sum(ignored=1),0),COALESCE(sum(ignored=0),0) FROM books WHERE recycled=0"))using(var r=q.ExecuteReader()){r.Read();counts=new{total=r.GetInt32(5),recent=r.GetInt32(1),favorites=r.GetInt32(2),newCount=r.GetInt32(3),ignored=r.GetInt32(4)};}
            var folders=Folders().Select(f=>new{path=f.Path.Replace('\\','/'),count=f.Count}).ToList();var result=new WebSnapshot(2,0,values.Select(x=>x.Book).ToList(),shelves,tags,total,counts,folders,IgnoredFolders(),Cursor.ToString());tx.Commit();return result;
        }
    }
    public WebBook WebGet(string id)
    {
        lock(_gate)
        {
            var book=Get(id);
            var metadata=MetadataValue(id);
            var shelves=Strings("SELECT shelf_id FROM document_shelves WHERE document_id=$id",("$id",id));
            return new(book.Id,metadata.GetProperty("title").GetString()!,book.Name,book.Folder.Replace('\\','/'),Strings("SELECT tag_id FROM document_tags WHERE document_id=$id ORDER BY tag_id",("$id",id)),shelves,book.Page,book.Pages,book.LastOpened,book.Favorite,book.Status=="finished",book.Discovered,Missing:book.Missing,IsNew:book.IsNew,Ignored:metadata.GetProperty("ignored").GetBoolean(),MetadataVersion:metadata.GetProperty("metadataVersion").GetInt64(),CoverVersion:$"{HeadRevision(id)?.RevisionId}:{book.Size}:{book.Modified}");
        }
    }
}
