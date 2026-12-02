namespace CampaignVault.Schema;

/// <summary>
/// How much schema tools/list advertises. Bound from <c>CampaignVault:ToolSchemaMode</c>
/// (env: <c>CampaignVault__ToolSchemaMode</c>).
/// </summary>
public enum ToolSchemaMode
{
    /// <summary>Constant, tiny schema: request envelope plus "consult skills / lookup kind=commit_schema" for verbs. Default.</summary>
    Stub,

    /// <summary>Tiered take_turn schema with a $defs entry per WorldChange $type (~7k tokens). Other tools stay trimmed.</summary>
    Full,

    /// <summary>
    /// No trimming anywhere: every tool keeps the SDK's reflection-generated input schema (take_turn's full
    /// polymorphic WorldChange anyOf with every field description, world_build's full entity shapes, every
    /// [Description]) and its real output schema. Output schemas are only listed when structured content is on
    /// (CampaignVault:Mcp:IncludeStructuredContent): an advertised outputSchema requires structuredContent, and
    /// that duplicates every result's payload, so it stays a separate opt-in. Tens of thousands of tokens per
    /// tools/list: for local setups where that doesn't matter.
    /// </summary>
    Complete
}
