using System;
using System.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Web.Script.Serialization;

// Each operation uses one short transaction. Values are bound, never interpolated.
sealed class Ledger:IDisposable {
    const string D="winsqlite3.dll";
    [DllImport(D,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_open16([MarshalAs(UnmanagedType.LPWStr)]string path,out IntPtr db);
    [DllImport(D,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_close(IntPtr db);
    [DllImport(D,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_busy_timeout(IntPtr db,int ms);
    [DllImport(D,CallingConvention=CallingConvention.Cdecl)] static extern IntPtr sqlite3_errmsg16(IntPtr db);
    [DllImport(D,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_prepare_v2(IntPtr db,byte[] sql,int n,out IntPtr stmt,IntPtr tail);
    [DllImport(D,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_bind_text(IntPtr stmt,int i,byte[] text,int n,IntPtr free);
    [DllImport(D,CallingConvention=CallingConvention.Cdecl)] static extern IntPtr sqlite3_column_text16(IntPtr stmt,int i);
    [DllImport(D,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_step(IntPtr stmt);
    [DllImport(D,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_finalize(IntPtr stmt);
    IntPtr db;
    void Ok(int rc){if(rc!=0)throw new IOException("SQLite "+rc+" "+Marshal.PtrToStringUni(sqlite3_errmsg16(db)));}
    public Ledger(string root){
        Directory.CreateDirectory(root);
        try{
            Ok(sqlite3_open16(Path.Combine(root,"consumers.sqlite3"),out db));Ok(sqlite3_busy_timeout(db,12000));
            Query("PRAGMA synchronous=FULL");
            Query("CREATE TABLE IF NOT EXISTS kv(k TEXT PRIMARY KEY, v TEXT NOT NULL)");
            Query("BEGIN IMMEDIATE");
        }catch{Dispose();throw;}
    }
    public void Dispose(){if(db!=IntPtr.Zero){sqlite3_close(db);db=IntPtr.Zero;}}
    public void Commit(){Query("COMMIT");}
    public List<string> Query(string sql,params string[] args){
        var result=new List<string>();IntPtr stmt;
        var raw=Encoding.UTF8.GetBytes(sql);Ok(sqlite3_prepare_v2(db,raw,raw.Length,out stmt,IntPtr.Zero));
        try{
            for(int i=0;i<args.Length;i++){
                var b=Encoding.UTF8.GetBytes(args[i]+"\0");
                Ok(sqlite3_bind_text(stmt,i+1,b,b.Length-1,new IntPtr(-1)));
            }
            int rc;
            while((rc=sqlite3_step(stmt))==100)result.Add(Marshal.PtrToStringUni(sqlite3_column_text16(stmt,0)));
            if(rc!=101)Ok(rc);
        }finally{sqlite3_finalize(stmt);}
        return result;
    }
    public string Get(string k){var list=Query("SELECT v FROM kv WHERE k=?",k);return list.Count>0?list[0]:null;}
    public void Put(string k,string v){Query("INSERT OR REPLACE INTO kv(k,v) VALUES(?,?)",k,v);}
    public void Drop(string k){Query("DELETE FROM kv WHERE k=?",k);}
    public IEnumerable<string> Keys(string prefix){return Query("SELECT k FROM kv WHERE k GLOB ? ORDER BY rowid",prefix+"*");}
    public string First(string prefix){var r=Query("SELECT k FROM kv WHERE k GLOB ? ORDER BY rowid LIMIT 1",prefix+"*");return r.Count==0?null:r[0];}
}
