using Leaf.Shared;
using System.Runtime.InteropServices;

namespace Leaf.Core;

public sealed partial class Catalog
{
    public static string LocationPathKey(string path)
    {
        path=Path.GetFullPath(path);string? parent=Path.GetDirectoryName(path);
        if(parent is null)return path.ToUpperInvariant();
        using var directory=CreateFileW(parent,0x80,7,IntPtr.Zero,3,0x02000000,IntPtr.Zero);
        if(!directory.IsInvalid&&GetFileInformationByHandleEx(directory,18,out var identity,24))
        {
            bool sensitive=GetDirectoryCaseSensitivity(directory,23,out uint flags,4)&&(flags&1)!=0;
            return $"{identity.Volume:x16}:{identity.Low:x16}{identity.High:x16}/"+(sensitive?Path.GetFileName(path):Path.GetFileName(path).ToUpperInvariant());
        }
        // A missing parent has no authoritative identity. This fallback reserves
        // its spelling until discovery can bind a real directory handle.
        return "unverified:"+path;
    }
    [DllImport("kernel32.dll",EntryPoint="GetFileInformationByHandleEx",SetLastError=true)]static extern bool GetDirectoryCaseSensitivity(Microsoft.Win32.SafeHandles.SafeFileHandle handle,int kind,out uint flags,uint size);
    void DiscoverUnified(IEnumerable<FileInfo> files,bool markNew=true,bool restoreDeleted=false)
    {
        foreach(var file in files)
        lock(_revisionGate)
        {
            if(!file.Exists||LibraryCleanup.IsRecycleBinPath(file.FullName))continue;
            string path=file.FullName,key=LocationPathKey(path);string? identity=FileIdentity(path);var parts=identity?.Split(':');long size=file.Length,modified=file.LastWriteTimeUtc.Ticks;
            lock(_gate)
            {
                using var tx=_db.BeginTransaction();string? location=null,document=null,previousIdentity=null;
                using(var q=Command("SELECT id,document_id,volume_key||':'||file_key FROM document_locations WHERE path_key=$key AND retired_at IS NULL",("$key",key)))using(var r=q.ExecuteReader())if(r.Read()){location=r.GetString(0);document=r.GetString(1);previousIdentity=r.IsDBNull(2)?null:r.GetString(2);}
                if(NotesEnabled&&location is not null&&Scalar("SELECT accepted_sha256 FROM shared_copy_locations WHERE location_id=$id",("$id",location)) is string accepted)
                {
                    // A linked backup may later become another edition. Verify direct
                    // opens as well as index changes before routing it to shared notes.
                    if(restoreDeleted||Convert.ToInt64(Scalar("SELECT observed_mtime FROM document_locations WHERE id=$id",("$id",location)))!=modified||Convert.ToInt64(Scalar("SELECT observed_size FROM document_locations WHERE id=$id",("$id",location)))!=size)
                    {
                        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                        if(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream))!=accepted)
                        {Execute("UPDATE document_locations SET retired_at=$now WHERE id=$id",("$now",Now),("$id",location));location=null;document=null;}
                    }
                }
                if(location is not null&&identity is not null&&previousIdentity is not null&&identity!=previousIdentity)
                {
                    Execute("UPDATE document_locations SET retired_at=$now,availability='missing',version=version+1 WHERE id=$id",("$now",Now),("$id",location));location=null;document=null;
                }
                if(location is null&&identity is not null)
                {
                    var candidates=new List<(string Id,string Document,string Path)>();using(var q=Command("SELECT id,document_id,local_path FROM document_locations WHERE volume_key=$volume AND file_key=$file AND retired_at IS NULL",("$volume",parts![0]),("$file",parts[1])))using(var r=q.ExecuteReader())while(r.Read())candidates.Add((r.GetString(0),r.GetString(1),r.GetString(2)));
                    var moved=candidates.Where(c=>!File.Exists(c.Path)).ToArray();if(moved.Length==1){location=moved[0].Id;document=moved[0].Document;}
                }
                if(document is null)
                {
                    document=NewId();location=NewId();Execute("INSERT INTO documents(id,title,added_at) VALUES($id,$title,$now)",("$id",document),("$title",Path.GetFileNameWithoutExtension(file.Name)),("$now",Now));
                    Execute("INSERT INTO document_locations(id,document_id,kind,local_path,path_key,file_name,folder) VALUES($id,$doc,'local_file',$path,$key,$name,$folder)",("$id",location),("$doc",document),("$path",path),("$key",key),("$name",file.Name),("$folder",file.DirectoryName));
                    Execute("UPDATE documents SET preferred_location_id=$loc WHERE id=$id",("$loc",location),("$id",document));
                    if(!markNew)Execute("INSERT INTO discovery_seen VALUES($id,$now)",("$id",document),("$now",Now));
                }
                Execute("UPDATE document_locations SET local_path=$path,path_key=$key,file_name=$name,folder=$folder,volume_key=$volume,file_key=$file,observed_size=$size,observed_mtime=$modified,availability=$available,checked_at=$now,version=version+CASE WHEN local_path<>$path OR COALESCE(observed_size,-1)<>$size OR COALESCE(observed_mtime,0)<>$modified THEN 1 ELSE 0 END WHERE id=$id",("$path",path),("$key",key),("$name",file.Name),("$folder",file.DirectoryName),("$volume",parts?.FirstOrDefault()),("$file",parts is {Length:>1}?parts[1]:null),("$size",size),("$modified",modified),("$available",(file.Attributes&FileAttributes.Offline)!=0?"cloud_only":"available"),("$now",Now),("$id",location));
                // Only an explicit open revives a recycled document. Background
                // index snapshots must not undo the user's recycle action.
                if(restoreDeleted)Execute("UPDATE documents SET deleted_at=NULL,metadata_version=metadata_version+1 WHERE id=$id AND deleted_at IS NOT NULL",("$id",document));
                tx.Commit();
            }
        }
    }
    void RelinkUnified(string document,string path)
    {
        var file=new FileInfo(path);if(!file.Exists||!file.Extension.Equals(".pdf",StringComparison.OrdinalIgnoreCase))throw new ProtocolException(ErrorCode.InvalidRequest,"Choose a local PDF.");
        string key=LocationPathKey(file.FullName);lock(_gate)
        {
            RequireDocument(document);if(Scalar("SELECT document_id FROM document_locations WHERE path_key=$key AND retired_at IS NULL",("$key",key)) is string owner&&owner!=document)throw new ProtocolException(ErrorCode.Conflict,"This path already belongs to another document.");
            using var tx=_db.BeginTransaction();string location=NewId();var identity=FileIdentity(file.FullName)?.Split(':');
            Execute("UPDATE document_locations SET retired_at=$now,availability='missing',version=version+1 WHERE document_id=$doc AND retired_at IS NULL",("$now",Now),("$doc",document));
            Execute("INSERT INTO document_locations(id,document_id,kind,local_path,path_key,file_name,folder,volume_key,file_key,observed_size,observed_mtime,availability) VALUES($id,$doc,'local_file',$path,$key,$name,$folder,$volume,$file,$size,$modified,'available')",("$id",location),("$doc",document),("$path",file.FullName),("$key",key),("$name",file.Name),("$folder",file.DirectoryName),("$volume",identity?.FirstOrDefault()),("$file",identity is {Length:>1}?identity[1]:null),("$size",file.Length),("$modified",file.LastWriteTimeUtc.Ticks));
            Execute("UPDATE documents SET preferred_location_id=$loc,metadata_version=metadata_version+1 WHERE id=$doc",("$loc",location),("$doc",document));tx.Commit();
        }
    }
    void RecycleUnified(string document,string path)
    {lock(_gate){Execute("UPDATE documents SET deleted_at=$now,metadata_version=metadata_version+1 WHERE id=$doc AND preferred_location_id IN(SELECT id FROM document_locations WHERE local_path=$path)",("$now",Now),("$doc",document),("$path",path));Execute("UPDATE document_locations SET availability='missing',version=version+1 WHERE document_id=$doc AND local_path=$path",("$doc",document),("$path",path));}}
    void RefreshUnified(IEnumerable<string> roots,CancellationToken cancellation,IReadOnlySet<string>? seen)
    {
        List<(string Id,string Path)> files=[];lock(_gate){using var q=Command("SELECT id,local_path FROM document_locations WHERE retired_at IS NULL AND kind='local_file'");using var r=q.ExecuteReader();while(r.Read())if(roots.Any(root=>Within(r.GetString(1),root)))files.Add((r.GetString(0),r.GetString(1)));}
        foreach(var f in files){if(cancellation.IsCancellationRequested)return;if(seen?.Contains(f.Path)==true)continue;bool missing=!File.Exists(f.Path);lock(_gate)Execute("UPDATE document_locations SET availability=$state WHERE id=$id AND availability<>$state",("$id",f.Id),("$state",missing?"missing":"available"));}
    }
}
