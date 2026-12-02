using System.Buffers.Binary;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Leaf.Core;

public sealed record NtfsNode(ulong Id,ulong Parent,string Name,uint Attributes)
{
    public bool Directory=>(Attributes&0x10)!=0;
}
public sealed record IndexedPdf(string Path,string Identity,uint Attributes);

public sealed class NtfsMap(string root,ulong serial,ulong rootId,ulong journalId,long cursor)
{
    public string Root {get;}=root;
    public ulong Serial {get;}=serial;
    public ulong RootId {get;}=rootId;
    public ulong JournalId {get;}=journalId;
    public long Cursor {get;set;}=cursor;
    public Dictionary<ulong,NtfsNode> Nodes {get;}=[];
    public HashSet<ulong> Changes {get;}=[];
    public int RecordsRead {get;private set;}

    public void ApplyBlock(ReadOnlySpan<byte> block,bool enumeration)
    {
        if(block.Length<8)throw new InvalidDataException("Truncated NTFS response.");
        int offset=8;
        while(offset<block.Length)
        {
            var record=block[offset..];
            if(record.Length<60)throw new InvalidDataException("Truncated USN record.");
            int length=checked((int)BinaryPrimitives.ReadUInt32LittleEndian(record));
            if(length<60||length>record.Length)throw new InvalidDataException("Invalid USN record length.");
            if(BinaryPrimitives.ReadUInt16LittleEndian(record[4..])!=2)throw new NotSupportedException("This NTFS record version is not supported.");
            ulong id=BinaryPrimitives.ReadUInt64LittleEndian(record[8..]);
            ulong parent=BinaryPrimitives.ReadUInt64LittleEndian(record[16..]);
            uint reason=BinaryPrimitives.ReadUInt32LittleEndian(record[40..]);
            uint attributes=BinaryPrimitives.ReadUInt32LittleEndian(record[52..]);
            int nameLength=BinaryPrimitives.ReadUInt16LittleEndian(record[56..]),nameOffset=BinaryPrimitives.ReadUInt16LittleEndian(record[58..]);
            if(nameOffset<60||nameOffset+nameLength>length||(nameLength&1)!=0)throw new InvalidDataException("Invalid USN filename bounds.");
            RecordsRead++;
            if(!enumeration&&(reason&0x200)!=0)
            {if(Nodes.Remove(id))Changes.Add(id);}
            else if(enumeration||(reason&0x1000)==0||(reason&0x2000)!=0)
            {
                var nameBytes=record.Slice(nameOffset,nameLength);
                bool directory=(attributes&0x10)!=0;
                // Decode names only for directories, PDFs, or an existing PDF being renamed away.
                bool pdf=nameLength>=8&&nameBytes[^8]=='.'&&nameBytes[^7]==0&&(nameBytes[^6]|32)=='p'&&nameBytes[^5]==0&&(nameBytes[^4]|32)=='d'&&nameBytes[^3]==0&&(nameBytes[^2]|32)=='f'&&nameBytes[^1]==0;
                if(directory||pdf)
                {
                    var name=Encoding.Unicode.GetString(nameBytes);
                    if(name is not "." and not ".."&&name.IndexOfAny(['\\','/','\0'])<0)
                    {
                        var next=new NtfsNode(id,parent,name,attributes);
                        if(!Nodes.TryGetValue(id,out var previous)||previous!=next){Nodes[id]=next;Changes.Add(id);}
                    }
                }
                else if(Nodes.Remove(id))Changes.Add(id);
            }
            offset+=length;
        }
    }

    public List<IndexedPdf> Pdfs()
    {
        var paths=new Dictionary<ulong,string>{{RootId,Root}};
        string? Resolve(ulong id)
        {
            var chain=new List<NtfsNode>();var visiting=new HashSet<ulong>();string? prefix;
            while(!paths.TryGetValue(id,out prefix))
            {
                if(!visiting.Add(id)||!Nodes.TryGetValue(id,out var node)||(chain.Count>0&&!node.Directory))return null;
                chain.Add(node);id=node.Parent;
            }
            for(int i=chain.Count-1;i>=0;i--){prefix=Path.Combine(prefix!,chain[i].Name);paths[chain[i].Id]=prefix;}
            return prefix;
        }
        var pdfs=new List<IndexedPdf>();
        foreach(var node in Nodes.Values)
            if(!node.Directory&&node.Name.EndsWith(".pdf",StringComparison.OrdinalIgnoreCase)&&Resolve(node.Id) is { } path)
                pdfs.Add(new(path,$"{Serial:x16}:{node.Id:x16}0000000000000000",node.Attributes));
        return pdfs;
    }
}

public sealed class NtfsCache(string directory)
{
    SqliteConnection Open(string root)
    {
        Directory.CreateDirectory(directory);
        var db=new SqliteConnection($"Data Source={Path.Combine(directory,$"ntfs-{char.ToUpperInvariant(root[0])}.db")}");db.Open();
        using var cmd=db.CreateCommand();cmd.CommandText="PRAGMA journal_mode=WAL; CREATE TABLE IF NOT EXISTS state(serial TEXT,root_id TEXT,journal_id TEXT,cursor INTEGER); CREATE TABLE IF NOT EXISTS nodes(id INTEGER PRIMARY KEY,parent INTEGER,name TEXT,attributes INTEGER);";cmd.ExecuteNonQuery();return db;
    }
    public NtfsMap? Load(string root)
    {
        using var db=Open(root);using var cmd=db.CreateCommand();cmd.CommandText="SELECT serial,root_id,journal_id,cursor FROM state";
        NtfsMap map;using(var reader=cmd.ExecuteReader()){if(!reader.Read())return null;map=new(root,Convert.ToUInt64(reader.GetString(0),16),Convert.ToUInt64(reader.GetString(1),16),Convert.ToUInt64(reader.GetString(2),16),reader.GetInt64(3));}
        cmd.CommandText="SELECT id,parent,name,attributes FROM nodes";using var rows=cmd.ExecuteReader();while(rows.Read()){var node=new NtfsNode(unchecked((ulong)rows.GetInt64(0)),unchecked((ulong)rows.GetInt64(1)),rows.GetString(2),unchecked((uint)rows.GetInt64(3)));map.Nodes[node.Id]=node;}return map;
    }
    public void Save(NtfsMap map,bool full)
    {
        using var db=Open(map.Root);using var tx=db.BeginTransaction();using var cmd=db.CreateCommand();cmd.Transaction=tx;
        if(full){cmd.CommandText="DELETE FROM nodes";cmd.ExecuteNonQuery();}
        cmd.CommandText="INSERT INTO nodes VALUES($id,$parent,$name,$attributes) ON CONFLICT(id) DO UPDATE SET parent=excluded.parent,name=excluded.name,attributes=excluded.attributes";
        var id=cmd.Parameters.Add("$id",SqliteType.Integer);var parent=cmd.Parameters.Add("$parent",SqliteType.Integer);var name=cmd.Parameters.Add("$name",SqliteType.Text);var attributes=cmd.Parameters.Add("$attributes",SqliteType.Integer);cmd.Prepare();
        foreach(var node in (full?map.Nodes.Values:map.Changes.Where(map.Nodes.ContainsKey).Select(key=>map.Nodes[key])))
        {id.Value=unchecked((long)node.Id);parent.Value=unchecked((long)node.Parent);name.Value=node.Name;attributes.Value=(long)node.Attributes;cmd.ExecuteNonQuery();}
        cmd.Parameters.Clear();cmd.CommandText="DELETE FROM nodes WHERE id=$id";id=cmd.Parameters.Add("$id",SqliteType.Integer);cmd.Prepare();
        foreach(var removed in map.Changes.Where(key=>!map.Nodes.ContainsKey(key))){id.Value=unchecked((long)removed);cmd.ExecuteNonQuery();}
        cmd.Parameters.Clear();cmd.CommandText="DELETE FROM state; INSERT INTO state VALUES($serial,$root,$journal,$cursor)";cmd.Parameters.AddWithValue("$serial",map.Serial.ToString("x16"));cmd.Parameters.AddWithValue("$root",map.RootId.ToString("x16"));cmd.Parameters.AddWithValue("$journal",map.JournalId.ToString("x16"));cmd.Parameters.AddWithValue("$cursor",map.Cursor);cmd.ExecuteNonQuery();tx.Commit();map.Changes.Clear();
    }
}
