// Read file metadata in the caller's isolated test tree. The native query
// includes compressed, resident and sparse files without estimating clusters.
using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace OneClash.SetupLab
{
    public sealed class Sizes
    {
        public long Logical {get;set;}
        public long Allocated {get;set;}
        public int Files {get;set;}
        public void Add(Sizes other)
        {
            Logical+=other.Logical;Allocated+=other.Allocated;Files+=other.Files;
        }
    }
    public sealed partial class Meter
    {
        [StructLayout(LayoutKind.Sequential)]
        struct StandardInfo
        {
            internal long AllocationSize,EndOfFile;
            internal uint Links;
            internal byte Pending,Directory;
        }
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,int kind,out StandardInfo info,int bytes);

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern SafeFileHandle CreateFileW(string file,int access,FileShare share,IntPtr security,int disposition,int flags,IntPtr template);

        static void Plain(string path)
        {
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                throw new InvalidOperationException("Link in verification tree.");
        }
        public static Sizes MeasureFile(string path)
        {
            Plain(path);
            // Metadata only. The extractor can keep a file open for exclusive writes.
            using var handle=CreateFileW(path,0,FileShare.ReadWrite|FileShare.Delete,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
            if(handle.IsInvalid)throw new IOException("Metadata unavailable.");
            if(!GetFileInformationByHandleEx(handle,1,out var info,Marshal.SizeOf<StandardInfo>())||
                info.Pending!=0||info.Directory!=0||info.Links!=1||info.AllocationSize<0||info.EndOfFile<0)
                throw new IOException("No unambiguous file size.");
            return new Sizes{Logical=info.EndOfFile,Allocated=info.AllocationSize,Files=1};
        }
        public static Sizes MeasureTree(string directory)
        {
            Plain(directory);
            var total=new Sizes();
            foreach(string file in Directory.EnumerateFiles(directory))total.Add(MeasureFile(file));
            foreach(string child in Directory.EnumerateDirectories(directory))total.Add(MeasureTree(child));
            return total;
        }
    }
}
