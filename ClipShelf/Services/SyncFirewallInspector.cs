using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Linq;
using System.Collections.Generic;
using System.Security.Principal;
using System.Security.AccessControl;

namespace ClipShelf;

// Read-only firewall evidence. Never creates/changes a rule, profile or policy.
internal static class SyncFirewallInspector
{
    internal static string Describe(bool enabled,bool blockAll,bool udpBlock,bool outboundBlock,bool udpAllow)
    {
        if(!enabled) return "系统防火墙未启用；是否能被对端发现仍需外部报文确认。";
        if(blockAll) return "系统防火墙正在阻止当前网络的全部入站连接，附近设备浏览及响应查询会受影响。";
        if(outboundBlock) return "检测到系统防火墙的 UDP 5353 出站阻止规则，服务发布和浏览查询可能被拦截。";
        if(udpBlock) return "检测到系统防火墙的 UDP 5353 入站阻止规则，附近设备浏览及响应查询可能被拦截。";
        if(!udpAllow) return "未找到当前网络允许本应用 UDP 5353 入站的规则，附近发现可能被系统拦截。请在 Windows 安全中心检查可信专用网络的应用权限；应用不会自行放行。";
        return "当前网络已有本应用 UDP 5353 允许规则；这不代表组播已到达对端。";
    }
    internal static string Read()
    {
        object? policyObject=null,rulesObject=null;
        try
        {
            var type=Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if(type is null) return "无法读取系统防火墙策略，请在 Windows 安全中心手动检查应用权限。";
            policyObject=Activator.CreateInstance(type);dynamic policy=policyObject!;
            int active=(int)policy.CurrentProfileTypes;
            int[] profiles = new[]{1,2,4}.Where(p=>(active&p)!=0).ToArray();
            if(profiles.Length==0) profiles = new[]{1,2,4};
            var profileEnabled=new Dictionary<int,bool>();
            var profileBlockAll=new Dictionary<int,bool>();
            var profileDefaultOutBlock=new Dictionary<int,bool>();
            var profileInBlock=new Dictionary<int,bool>();
            var profileInAllow=new Dictionary<int,bool>();
            var profileOutBlock=new Dictionary<int,bool>();
            var profileOutAllow=new Dictionary<int,bool>();
            using var identity=WindowsIdentity.GetCurrent();
            var sids=(identity.Groups?.Select(g=>g.Value) ?? Enumerable.Empty<string>()).Append(identity.User?.Value ?? "").Append("S-1-1-0").ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach(int profile in profiles)
            {
                profileEnabled[profile]=(bool)policy.FirewallEnabled[profile];
                profileBlockAll[profile]=(bool)policy.BlockAllInboundTraffic[profile];
                profileDefaultOutBlock[profile]=(int)policy.DefaultOutboundAction[profile]==0;
                profileInBlock[profile]=profileInAllow[profile]=profileOutBlock[profile]=profileOutAllow[profile]=false;
            }
            string application=Path.GetFullPath(Environment.ProcessPath!);
            rulesObject=policy.Rules;
            foreach(dynamic rule in (System.Collections.IEnumerable)rulesObject)
            {
                try
                {
                    int ruleProfiles=(int)rule.Profiles;
                    int protocol=(int)rule.Protocol;
                    if(!(bool)rule.Enabled || (ruleProfiles&active)==0 || (protocol!=17 && protocol!=256)) continue;
                    if(!AppliesToDesktop((string?)rule.LocalAppPackageId,(string?)rule.LocalUserAuthorizedList,sids)) continue;
                    if(!string.IsNullOrEmpty((string?)rule.RemoteUserAuthorizedList) || !string.IsNullOrEmpty((string?)rule.RemoteMachineAuthorizedList)) continue;
                    string program=(string)rule.ApplicationName ?? "";
                    if(program.Length!=0 && !string.Equals(Environment.ExpandEnvironmentVariables(program),application,StringComparison.OrdinalIgnoreCase)) continue;
                    if(!string.IsNullOrEmpty((string)rule.ServiceName) && (string)rule.ServiceName!="*") continue;
                    int direction=(int)rule.Direction;
                    if(protocol==17)
                    {
                        if(direction==1 && !PortMatches((string)rule.LocalPorts)) continue;
                        if(direction!=1 && (!PortMatches((string)rule.LocalPorts) || !PortMatches((string)rule.RemotePorts))) continue;
                    }
                    // Scoped rules are not proof of general reachability or a general block.
                    string remote=(string)rule.RemoteAddresses;
                    if(remote!="*" && remote!="LocalSubnet") continue;
                    bool block=(int)rule.Action==0;
                    foreach(int profile in profiles)
                    {
                        if((ruleProfiles&profile)==0) continue;
                        if(direction==1) { if(block) profileInBlock[profile]=true; else profileInAllow[profile]=true; }
                        else { if(block) profileOutBlock[profile]=true; else profileOutAllow[profile]=true; }
                    }
                }
                catch(COMException) { }
                finally { if(Marshal.IsComObject(rule)) Marshal.ReleaseComObject(rule); }
            }
            bool anyEnabled = profiles.Any(p=>profileEnabled[p]);
            if(!anyEnabled) return Describe(false,false,false,false,false);
            // If at least one active profile (e.g. Private LAN alongside a Public virtual/VPN NIC) permits UDP 5353 cleanly, do not report a false block.
            bool anyCleanAllowed = profiles.Any(p => !profileEnabled[p] || (!profileBlockAll[p] && !profileInBlock[p] && profileInAllow[p] && !profileOutBlock[p] && (!profileDefaultOutBlock[p] || profileOutAllow[p])));
            if(anyCleanAllowed) return Describe(true,false,false,false,true);
            var enabledProfiles = profiles.Where(p=>profileEnabled[p]).ToArray();
            bool blockAll = enabledProfiles.All(p=>profileBlockAll[p]);
            bool defaultOutboundBlock = enabledProfiles.All(p=>profileDefaultOutBlock[p] && !profileOutAllow[p]);
            bool outboundBlock = enabledProfiles.Any(p=>profileOutBlock[p]);
            bool udpBlock = enabledProfiles.Any(p=>profileInBlock[p]);
            bool allow = enabledProfiles.Any(p=>profileInAllow[p] && !profileInBlock[p]);
            if(defaultOutboundBlock) return "系统防火墙默认阻止出站，未找到本应用 UDP 5353 允许规则，服务发布及浏览查询可能被拦截。";
            return Describe(true,blockAll,udpBlock,outboundBlock,allow);
        }
        catch(Exception) { return "无法读取系统防火墙策略，不能判断系统是否放行。请在 Windows 安全中心检查应用权限。"; }
        finally { if(rulesObject is not null && Marshal.IsComObject(rulesObject))Marshal.ReleaseComObject(rulesObject);if(policyObject is not null && Marshal.IsComObject(policyObject))Marshal.ReleaseComObject(policyObject); }
    }
    internal static bool AppliesToDesktop(string? packageId,string? authorizedUsers,IEnumerable<string> tokenSids)
    {
        // This is an unpackaged desktop executable. App-container/package rules
        // must never be treated as a global block on every desktop program.
        if(!string.IsNullOrWhiteSpace(packageId) && packageId!="*") return false;
        if(string.IsNullOrWhiteSpace(authorizedUsers)) return true;
        try
        {
            var descriptor=new RawSecurityDescriptor(authorizedUsers);
            if(descriptor.DiscretionaryAcl is null) return true;
            var sids=tokenSids.ToHashSet(StringComparer.OrdinalIgnoreCase);bool allowed=false;
            foreach(GenericAce ace in descriptor.DiscretionaryAcl)
                if(ace is CommonAce entry && sids.Contains(entry.SecurityIdentifier.Value))
                { if(entry.AceQualifier==AceQualifier.AccessDenied)return false;if(entry.AceQualifier==AceQualifier.AccessAllowed)allowed=true; }
            return allowed;
        }
        catch(ArgumentException) { return false; }
    }
    private static bool PortMatches(string ports)
    {
        foreach(var part in ports.Split(','))
        { if(part=="*" || part=="5353")return true;var range=part.Split('-');if(range.Length==2 && int.TryParse(range[0],out int lo) && int.TryParse(range[1],out int hi) && lo<=5353 && hi>=5353)return true; }
        return false;
    }
}
