using ModernTinyWall.TinyWall;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ModernTinyWall.Services;

internal interface IConnectionsService
{
    Task<IReadOnlyList<ConnectionRow>> GetConnectionsAsync(ConnectionQuery query, CancellationToken cancellationToken = default);
    Task<ConnectionHistorySnapshot> GetHistorySnapshotAsync(CancellationToken cancellationToken);
}

internal sealed record ConnectionQuery(bool ShowActive, bool ShowListening, bool ShowBlocked, string SearchText);

internal sealed record ConnectionHistorySnapshot(IReadOnlyList<ConnectionRow> Rows, bool BlockedLogAvailable);
