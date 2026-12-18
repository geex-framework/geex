using System.Linq;
using Microsoft.AspNetCore.Authorization;

namespace Geex.Extensions.Authorization.Core.Casbin
{
    public class CasbinRequirement : IAuthorizationRequirement
    {
        public string Mod { get; }
        public string Obj { get; }
        public string Field { get; set; }

        public CasbinRequirement(string policyName)
        {
            var split = policyName.Split('_');
            Mod = split.ElementAtOrDefault(0) ?? "";
            this.Obj = split.ElementAtOrDefault(1) ?? "";
            this.Field = split.ElementAtOrDefault(2) ?? "";
        }

    }
}
