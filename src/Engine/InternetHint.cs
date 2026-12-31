using System.Collections;
using System.Runtime.InteropServices;

namespace OneClash.Engine;

// Use Windows' existing, per-adapter internet checks. The aggregate result
// could describe the TUN, and an offline/unknown result may mean NCSI is off.
internal static class InternetHint
{
    [ComImport,Guid("DCB00000-570F-4A9B-8D69-199FDBA5723B"),InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface IManager
    {
        object GetNetworks(int flags);
        object GetNetwork(Guid id);
        [return:MarshalAs(UnmanagedType.Interface)]
        object GetNetworkConnections();
    }
    [ComImport,Guid("DCB00005-570F-4A9B-8D69-199FDBA5723B"),InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface IConnection
    {
        object GetNetwork();
        bool GetIsConnectedToInternet();
        bool GetIsConnected();
        int GetConnectivity();
        Guid GetConnectionId();
        Guid GetAdapterId();
    }

    internal static Dictionary<Guid,int> Snapshot()
    {
        try{return Read();}
        catch(Exception e) when(e is not OutOfMemoryException){return [];}
    }
    internal static AddressPolicy Apply(AddressPolicy routes,List<Guid> adapters,Dictionary<Guid,int>? snapshot=null)
    {
        if(!routes.V4||!routes.V6||adapters.Count==0)return routes;
        try
        {
            var hints=snapshot??Read();
            if(adapters.Any(id=>!hints.ContainsKey(id)))return routes;
            var mask=adapters.Aggregate(0,(m,id)=>m|hints[id]);
            return WithConnectivity(routes,mask);
        }
        catch(Exception e) when(e is not OutOfMemoryException){return routes;}
    }

    internal static AddressPolicy WithConnectivity(AddressPolicy routes,int mask)
    {
        const int internet4=0x40,internet6=0x400,local4=0x30,local6=0x300;
        // Do not pin a family when checks are disabled or both are unknown.
        if(routes.V4&&routes.V6)
        {
            if((mask&internet4)!=0&&(mask&internet6)==0&&(mask&local6)!=0)return new(true,false);
            if((mask&internet6)!=0&&(mask&internet4)==0&&(mask&local4)!=0)return new(false,true){LocalV4=true};
        }
        return routes;
    }

    static Dictionary<Guid,int> Read()
    {
        Dictionary<Guid,int> result=[];
        var type=Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"))!;
        var manager=(IManager)Activator.CreateInstance(type)!;
        try
        {
            var list=(IEnumerable)manager.GetNetworkConnections();
            try
            {
                foreach(IConnection connection in list)
                {
                    try{result[connection.GetAdapterId()]=connection.GetConnectivity();}
                    finally{Marshal.ReleaseComObject(connection);}
                }
            }
            finally{Marshal.ReleaseComObject(list);}
        }
        finally{Marshal.ReleaseComObject(manager);}
        return result;
    }
}
