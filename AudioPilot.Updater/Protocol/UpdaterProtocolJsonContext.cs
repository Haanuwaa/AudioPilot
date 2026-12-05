using System.Text.Json.Serialization;

namespace AudioPilot.UpdateProtocol;

[JsonSourceGenerationOptions]
[JsonSerializable(typeof(UpdaterEndpoint))]
[JsonSerializable(typeof(UpdaterControlRequest))]
[JsonSerializable(typeof(UpdaterControlReply))]
[JsonSerializable(typeof(UpdateLaunch))]
[JsonSerializable(typeof(UpdateMessage))]
[JsonSerializable(typeof(PortableLayoutDescriptor))]
internal sealed partial class UpdaterProtocolJsonContext : JsonSerializerContext;
