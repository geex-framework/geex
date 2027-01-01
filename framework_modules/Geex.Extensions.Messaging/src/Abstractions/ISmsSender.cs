using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Geex.Extensions.Messaging;

public interface ISmsSender
{
    Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

    Task SendAsync(string phoneNumber, IReadOnlyList<string> templateParams, CancellationToken cancellationToken = default);
}
