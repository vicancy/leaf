using Leaf.Shared;
using System.Text.Json;

namespace Leaf.Core;

public sealed partial class Catalog
{
    sealed record LibraryMutation(object Value,string Document,string Entity,long Version,bool Changed=true);

    void RecordSharedMutation(string method,LibraryMutation mutation)
    {
        if(mutation.Changed)
            BookmarkExecute("INSERT INTO change_log(document_id,entity_id,kind,version,created_at) VALUES($doc,$id,$kind,$version,$now)",("$doc",mutation.Document),("$id",mutation.Entity),("$kind",method),("$version",mutation.Version),("$now",Now));
    }

    // All shared writers commit their mutation, event and retry receipt together.
    // Business failures roll back only the mutation and retain a replayable receipt.
    JsonElement ExecuteSharedCommand(SharedClient client,string method,JsonElement parameters,
        Func<LibraryMutation> mutate,ApiError constraintError)
    {
        string Identity(string key)
        {
            if(!parameters.TryGetProperty(key,out var value)||value.ValueKind!=JsonValueKind.String||value.GetString() is not {Length:>=1 and <=100} text)
                throw new ProtocolException(ErrorCode.InvalidRequest,"Invalid "+key+".");
            return text;
        }
        string operation=Identity("operationId"),epoch=Identity("writerEpoch"),hash=Digest(method+Canonical(parameters));
        lock(_gate)
        {
            using var tx=_db.BeginTransaction();
            if(Convert.ToInt64(BookmarkScalar("SELECT COALESCE(MAX(expires_at),0) FROM client_epochs WHERE id=$epoch AND client_id=$client",("$epoch",epoch),("$client",client.ClientId)))<=Now)
                throw new ProtocolException(ErrorCode.ResyncRequired,"Reconnect before submitting an expired command.");
            var query=BookmarkSql("SELECT request_hash,result_json FROM operation_receipts WHERE client_id=$client AND writer_epoch=$epoch AND operation_id=$operation",("$client",client.ClientId),("$epoch",epoch),("$operation",operation));
            using(var reader=query.ExecuteReader())
                if(reader.Read())
                {
                    if(reader.GetString(0)!=hash)throw new ProtocolException(ErrorCode.InvalidRequest,"This operation ID was already used for a different change.");
                    using var receipt=JsonDocument.Parse(reader.GetString(1));return receipt.RootElement.Clone();
                }
            if(Convert.ToInt32(BookmarkScalar("SELECT count(*) FROM operation_receipts"))>=100000)
                throw new ProtocolException(ErrorCode.ResourceLimit,"The retry history is full; no accepted receipts were removed.");
            JsonElement result;
            tx.Save("shared_mutation");
            try
            {
                var changed=mutate();
                RecordSharedMutation(method,changed);
                object value=changed.Value;
                if(value is LibraryAnnotation note&&JsonSerializer.SerializeToUtf8Bytes(value,Wire.Json).Length>180000)
                    value=new{id=note.Id,documentId=note.DocumentId,version=note.Version,partial=true};
                result=JsonSerializer.SerializeToElement(new{ok=true,value,eventCursor=Cursor.ToString()},Wire.Json);
            }
            catch(ProtocolException e)
            {
                tx.Rollback("shared_mutation");
                result=JsonSerializer.SerializeToElement(new{ok=false,error=new ApiError(e.Code,e.Message,e.Details)},Wire.Json);
            }
            catch(Microsoft.Data.Sqlite.SqliteException e)when(e.SqliteErrorCode==19)
            {
                tx.Rollback("shared_mutation");
                result=JsonSerializer.SerializeToElement(new{ok=false,error=constraintError},Wire.Json);
            }
            tx.Release("shared_mutation");
            BookmarkExecute("INSERT INTO operation_receipts VALUES($client,$epoch,$operation,$hash,$result,$cursor,$now)",("$client",client.ClientId),("$epoch",epoch),("$operation",operation),("$hash",hash),("$result",result.GetRawText()),("$cursor",Cursor),("$now",Now));
            tx.Commit();return result;
        }
    }
}
