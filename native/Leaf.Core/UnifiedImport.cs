using Leaf.Shared;
using System.Text.Json;

namespace Leaf.Core;

public sealed partial class Catalog
{
    public object StageLibraryImport(string source,string legacyId,string raw,bool dryRun)
    {
        if(!Unified)throw new ProtocolException(ErrorCode.UpgradeRequired,"Enable the shared library first.");
        if(source.Length is <1 or >120||legacyId.Length is <1 or >2000)throw new ProtocolException(ErrorCode.InvalidRequest,"Invalid source identity.");
        using var json=JsonDocument.Parse(raw);var input=json.RootElement;
        BookmarkText(input.GetProperty("title").GetString()!,1000,true);
        foreach(var kind in new[]{"tags","shelves"}){if(input.GetProperty(kind).GetArrayLength()>200)throw new ProtocolException(ErrorCode.ResourceLimit,"Import at most 200 names per document.");foreach(var name in input.GetProperty(kind).EnumerateArray())NameKey.Create(name.GetString()!);}
        input.GetProperty("favorite").GetBoolean();input.GetProperty("finished").GetBoolean();input.GetProperty("page").GetInt32();input.GetProperty("lastOpened").GetInt64();
        string importSource="metadata:"+source+":"+Digest(legacyId);
        lock(_gate)
        {
            RegisterMigrationSource(importSource,raw);
            string? document=Scalar("SELECT document_id FROM document_associations WHERE namespace=$source AND legacy_id=$id",("$source",source),("$id",legacyId)) as string;
            string? expected=Scalar("SELECT sha256 FROM document_associations WHERE namespace=$source AND legacy_id=$id",("$source",source),("$id",legacyId)) as string;
            bool linked=document is not null&&HeadRevision(document)?.Sha256==expected;
            if(!dryRun)Execute("INSERT OR IGNORE INTO migration_items VALUES($source,$id,$doc,NULL,$status,$reason,$raw)",("$source",importSource),("$id",legacyId),("$doc",document),("$status",linked?"conflict":"unresolved"),("$reason",linked?"Review imported metadata, memberships and reading position before applying. Matching names will reuse existing tags/shelves; existing progress is retained.":"Verify an explicit document association before importing metadata."),("$raw",raw));
            return new{documentId=document,dryRun,imported=0,unresolved=1,source=importSource};
        }
    }
    LibraryMutation ResolveLibraryImport(JsonElement p)
    {
        string source=p.GetProperty("namespace").GetString()!,legacyId=p.GetProperty("legacyId").GetString()!,action=p.GetProperty("action").GetString()!;
        string? document;string raw,status;
        using(var q=Command("SELECT document_id,raw_json,status FROM migration_items WHERE namespace=$source AND legacy_id=$id",("$source",source),("$id",legacyId)))using(var r=q.ExecuteReader())
        {if(!r.Read())throw new ProtocolException(ErrorCode.NotFound,"This import is unavailable.");document=r.IsDBNull(0)?null:r.GetString(0);raw=r.GetString(1);status=r.GetString(2);}
        if(status.StartsWith("resolved:"))return new(new{resolved=true},document??"",legacyId,1,false);
        if(action is not("keep-current" or "use-imported"))throw new ProtocolException(ErrorCode.InvalidRequest,"Choose how to resolve this import.");
        using var json=JsonDocument.Parse(raw);var input=json.RootElement;
        if(action=="use-imported")
        {
            if(source=="library-metadata")
            {
                string kind=input.GetProperty("kind").GetString()!;
                if(kind is not("tag" or "shelf"))throw new ProtocolException(ErrorCode.InvalidRequest,"This item needs its original source to be reviewed.");
                string name=NameKey.Display(p.GetProperty("name").GetString()!),key=NameKey.Create(name),id=input.GetProperty("id").GetString()!,table=kind=="tag"?"tags":"shelves";
                Execute("INSERT INTO "+table+(kind=="tag"?"(id,name,name_key,color_rgb) VALUES($id,$name,$key,$color)":"(id,name,name_key) VALUES($id,$name,$key)"),("$id",id),("$name",name),("$key",key),("$color",kind=="tag"?Convert.ToInt32(input.GetProperty("color").GetString()!.TrimStart('#'),16):0));
                foreach(var member in input.GetProperty("members").EnumerateArray())Execute("INSERT INTO "+(kind=="tag"?"document_tags":"document_shelves")+" VALUES($doc,$id)",("$doc",member.GetString()),("$id",id));
            }
            else if(source.StartsWith("metadata:",StringComparison.Ordinal)&&document is not null&&status=="conflict")
            {
                var before=MetadataValue(document);long version=before.GetProperty("metadataVersion").GetInt64();if(version!=p.GetProperty("expectedVersion").GetInt64())throw new ProtocolException(ErrorCode.Conflict,"This document changed. Compare again before importing.",before);
                Execute("UPDATE documents SET title=$title,favorite=$favorite,status=$status,metadata_version=metadata_version+1 WHERE id=$doc",("$title",input.GetProperty("title").GetString()),("$favorite",input.GetProperty("favorite").GetBoolean()?1:0),("$status",input.GetProperty("finished").GetBoolean()?"finished":input.GetProperty("lastOpened").GetInt64()>0?"reading":"unread"),("$doc",document));
                foreach(var kind in new[]{"tag","shelf"})foreach(var value in input.GetProperty(kind=="tag"?"tags":"shelves").EnumerateArray())
                {
                    string table=kind=="tag"?"tags":"shelves",name=NameKey.Display(value.GetString()!),key=NameKey.Create(name);
                    string? id=Scalar("SELECT id FROM "+table+" WHERE name_key=$key",("$key",key)) as string;
                    if(id is null){id=NewId();Execute("INSERT INTO "+table+(kind=="tag"?"(id,name,name_key,color_rgb) VALUES($id,$name,$key,15327694)":"(id,name,name_key) VALUES($id,$name,$key)"),("$id",id),("$name",name),("$key",key));}
                    Execute("INSERT OR IGNORE INTO "+(kind=="tag"?"document_tags":"document_shelves")+" VALUES($doc,$id)",("$doc",document),("$id",id));
                }
                // Import never displaces an active or previously saved position.
                var revision=HeadRevision(document)!;int page=input.GetProperty("page").GetInt32()-1;long opened=input.GetProperty("lastOpened").GetInt64();
                if(page>=0&&page<revision.PageCount&&opened>0&&!_readingLeases.ContainsKey(document))Execute("INSERT OR IGNORE INTO reading_state VALUES($doc,$rev,$page,0,'import',0,$opened,$opened,$now)",("$doc",document),("$rev",revision.RevisionId),("$page",page),("$opened",opened),("$now",Now));
            }
            else throw new ProtocolException(ErrorCode.SourceChanged,"Reassociate this source before importing.");
        }
        Execute("UPDATE migration_items SET status=$status WHERE namespace=$source AND legacy_id=$id",("$status","resolved:"+action),("$source",source),("$id",legacyId));
        return new(new{resolved=true},document??"",legacyId,1);
    }
}
