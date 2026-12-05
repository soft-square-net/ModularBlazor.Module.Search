using System.Text.Json;

namespace soft.square.net.WebApi.Modules.Search.UseCases;

/// <summary>
/// The module's own serializer options. Never <see cref="JsonSerializerOptions.Web"/> for a module type: that instance
/// is the runtime's and keeps what it has seen, so the module could not unload.
/// </summary>
public static class ModuleJson
{
    public static JsonSerializerOptions Web { get; } = new(JsonSerializerDefaults.Web);
}
