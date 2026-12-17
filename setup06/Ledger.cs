using System;
using System.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Web.Script.Serialization;

// Each operation uses one short transaction. Values are bound, never interpolated.
sealed class Ledger:IDisposable {
    const string D="winsqlite3.dll";
    [DllImport(D,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_open_v2(byte[] path,out IntPtr db,int flags,IntPtr vfs);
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
    public Ledger(string file,bool write){
        try{
            Ok(sqlite3_open_v2(Encoding.UTF8.GetBytes(file+"\0"),out db,write?2:1,IntPtr.Zero));
            Ok(sqlite3_busy_timeout(db,1500));
            Query(write?"BEGIN IMMEDIATE":"BEGIN");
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
}
