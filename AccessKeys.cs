using System.Security.Cryptography;
using System.Text;

namespace Godbert;

sealed class AccessKeys
{
    public const string Definitions="GitHub definitions", Paths="GitHub paths";
    public Dictionary<string,string> Protected {get;set;}=new();
    static string Id(string role,string address)=>role+"@"+address;
    public bool Has(string role,string address="")=>Protected.ContainsKey(Id(role,address));
    public string Read(string role,string address="")
    {
        string id=Id(role,address);
        if(!Protected.TryGetValue(id,out var data))return "";
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("Windows account protection required.");
        return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(data),Encoding.UTF8.GetBytes(id),DataProtectionScope.CurrentUser));
    }
    public void Store(string role,string value,string address="")
    {
        string id=Id(role,address);
        if(value==""){Protected.Remove(id);return;}
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("Windows account protection required.");
        Protected[id]=Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value),Encoding.UTF8.GetBytes(id),DataProtectionScope.CurrentUser));
    }
}
