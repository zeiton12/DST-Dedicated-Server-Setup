using DSTHosting.Core;

namespace DSTHosting.Panel;

public sealed record PeerRecord(
    int Id,
    string Name,
    string Address,
    string PublicKey,
    string PrivateKey,
    bool Enabled,
    DateTimeOffset CreatedAt,
    int? UserId = null);

public sealed record ConfigWriteRequest(string Content);
