using Leaf.Core;
using Microsoft.Data.Sqlite;
using System.Reflection;

internal static class UnifiedMigrationVerification
{
    public static void CheckAtomicity(string source,Action<bool,string> check)
    {
        string path=Path.Combine(Path.GetDirectoryName(source)!,"interrupted-unified.db");File.Copy(LegacyStore.Backup(source),path);
        using var catalog=new Catalog(path,true);var db=(SqliteConnection)typeof(Catalog).GetField("_db",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(catalog)!;
        var migrate=typeof(Catalog).GetMethod("CreateUnifiedSchema",BindingFlags.Instance|BindingFlags.NonPublic)!;
        SQLitePCL.strdelegate_authorizer authorizer=(_,action,table,_,_,_)=>action==SQLitePCL.raw.SQLITE_INSERT&&table=="documents"?SQLitePCL.raw.SQLITE_DENY:SQLitePCL.raw.SQLITE_OK;
        SQLitePCL.raw.sqlite3_set_authorizer(db.Handle,authorizer,null);bool failed=false;
        try{migrate.Invoke(catalog,null);}catch(TargetInvocationException e)when(e.InnerException is SqliteException){failed=true;}finally{SQLitePCL.raw.sqlite3_set_authorizer(db.Handle,(SQLitePCL.strdelegate_authorizer)null!,null);}
        using var q=db.CreateCommand();q.CommandText="PRAGMA user_version";check(failed&&Convert.ToInt32(q.ExecuteScalar())==6,"Interrupted identity migration rolls back schema generation");q.CommandText="SELECT count(*) FROM books";check(Convert.ToInt32(q.ExecuteScalar())==5,"Interrupted identity migration retains every original document row");
        migrate.Invoke(catalog,null);q.CommandText="PRAGMA foreign_key_check";using var r=q.ExecuteReader();check(catalog.Unified&&!r.Read(),"Retrying the rolled-back migration produces valid final references");
    }
}
