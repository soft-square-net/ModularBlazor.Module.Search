using System.Security.Cryptography;
using System.Text;

namespace soft.square.net.Search.Indexing;

/// <summary>
/// One index per tenant: queries and writes use the alias <c>{prefix}-{tenant}-docs</c>, which names the index
/// <c>{prefix}-{tenant}-docs-v{n}</c> (<see cref="IndexDefinition.MappingVersion"/>).
/// </summary>
public static class IndexNames
{
    /// <summary>
    /// The tenant's alias. A tenant id that index names cannot hold as it is (upper case, other characters) is cleaned
    /// and gets a hash after a dot, which no kept id has: two tenants never share an alias.
    /// </summary>
    public static string Alias(string prefix, string tenantId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        var safe = new string(tenantId.ToLowerInvariant().Where(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_').Take(80).ToArray());
        if (safe != tenantId)
            safe += "." + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(tenantId)).AsSpan(0, 6));
        return $"{prefix}-{safe}-docs";
    }

    public static string Index(string alias, int version) => $"{alias}-v{version}";
}
