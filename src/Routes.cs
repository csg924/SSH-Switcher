// SPDX-License-Identifier: LicenseRef-MITNC-1.1
// Copyright (C) 2026 SSH Switcher contributors

using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Linq;
using System.Net;
using System.Collections.Generic;

static class Routes {
    [DllImport("iphlpapi.dll")] static extern uint GetIpForwardTable(IntPtr data,ref int len,bool sort);
    internal static bool CheckOne(bool active,Entry targetEntry){
        int n=0;
        GetIpForwardTable(IntPtr.Zero,ref n,false);
        if(n<4||n>10000000)return false;
        IntPtr buf=Marshal.AllocHGlobal(n);
        try {
            if(GetIpForwardTable(buf,ref n,false)!=0)return false;
            int count=Marshal.ReadInt32(buf),iface=-1,total=0;
            if(count<0||count>(n-4)/56)return false;
            foreach(var x in NetworkInterface.GetAllNetworkInterfaces()){
               if(x.Name.Equals(LocalRoute.Device,StringComparison.OrdinalIgnoreCase)&&x.OperationalStatus==OperationalStatus.Up)
                  iface=x.GetIPProperties().GetIPv4Properties().Index;
            }
            if(active!=(iface>=0))return false;
            int target=BitConverter.ToInt32(IPAddress.Parse(targetEntry.HostName).GetAddressBytes(),0);
            for(int i=0;i<count;i++){
               int j=4+56*i;
               int dest=Marshal.ReadInt32(buf,j);
               int mask=Marshal.ReadInt32(buf,j+4);
               int dev=Marshal.ReadInt32(buf,j+16);
               if(iface>=0&&dev==iface&&mask==0)return false;
               if(dest==target&&mask==-1) {
                 if(!active||dev!=iface)return false;
                 total++;
               }
            }
            return total==(active?1:0);
        } finally {Marshal.FreeHGlobal(buf);}
    }
}

