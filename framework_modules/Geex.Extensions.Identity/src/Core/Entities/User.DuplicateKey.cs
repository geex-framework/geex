using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MongoDB.Driver;
using MongoDB.Entities;
using MongoDB.Entities.Interceptors;

namespace Geex.Extensions.Identity.Core.Entities;

public partial class User : IDuplicateKeyResolver
{
    async Task<string?> IDuplicateKeyResolver.ResolveDuplicateFieldAsync(DbContext context, CancellationToken cancellation)
    {
        // Read committed owners outside the failed transaction. Exclude the edited account's unchanged keys.
        var keys = Builders<User>.Filter;
        var occupied = keys.Eq(x => x.UsernameScope, UsernameScope) & keys.Eq(x => x.Username, Username);
        if (!string.IsNullOrEmpty(PhoneNumber))
            occupied |= keys.Eq(x => x.TenantCode, TenantCode) & keys.Eq(x => x.PhoneNumber, PhoneNumber);
        if (!string.IsNullOrEmpty(Email))
            occupied |= keys.Eq(x => x.TenantCode, TenantCode) & keys.Eq(x => x.Email, Email);
        var owners = await context.Collection<User>().Find(keys.Ne(x => x.Id, Id) & occupied)
            .Project(x => new { x.Username, x.PhoneNumber, x.Email }).Limit(3).ToListAsync(cancellation);
        if (owners.Any(x => x.Username == Username)) return nameof(Username);
        if (!string.IsNullOrEmpty(PhoneNumber) && owners.Any(x => x.PhoneNumber == PhoneNumber)) return nameof(PhoneNumber);
        if (!string.IsNullOrEmpty(Email) && owners.Any(x => x.Email == Email)) return nameof(Email);
        return null;
    }
}
