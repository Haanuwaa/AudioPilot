using System.Text.Json.Serialization;

namespace AudioPilot.UpdateProtocol;

[JsonSourceGenerationOptions]
[JsonSerializable(typeof(UpdaterEndpoint))]
[JsonSerializable(typeof(UpdaterControlRequest))]
[JsonSerializable(typeof(UpdaterControlReply))]
[JsonSerializable(typeof(UpdateLaunch))]
[JsonSerializable(typeof(UpdateMessage))]
[JsonSerializable(typeof(PortableLayoutDescriptor))]
[JsonSerializable(typeof(UpdateClientPolicy))]
[JsonSerializable(typeof(UpdateMutationLease.Binding))]
[JsonSerializable(typeof(UpdateMutationLease.Deployment))]
[JsonSerializable(typeof(UpdateMutationLease.Recovery))]
internal sealed partial class UpdaterProtocolJsonContext : JsonSerializerContext;
