using System;
using System.Linq;
using System.Text.Json;
using CampaignVault.Schema;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Xunit;

namespace CampaignVault.Tests;

/// <summary>
/// tools/list is paid on every session before the first turn. Builds the tool collection the way
/// Program.cs does (WithToolsFromAssembly + AddCampaignVaultToolSchemas) and pins its size.
/// Session 1 audit: 51,853 → 21,973 chars (compact JSON, 18 tools, Stub mode). This serializer escapes
/// non-ASCII, so it reads ~22.6k for the same set. After the lookup merge (16 tools): "/" 21.1k,
/// "/play" 16.3k, "/build" 11.9k in this serializer. With prose trims, live: "/" 19.5k, "/play" 12.5k,
/// "/build" 11.4k. world_build then left /play (mid-play seeding is a take_turn change), shrinking it further.
/// </summary>
public class ToolListBudgetTests(ITestOutputHelper output)
{
    // +100 (21_000 → 21_100) for take_turn's narrative field: a log entry with content, not a one-sentence summary
    // (NARRATION_LENGTH_PLAN.md, D2). Deliberate, not a regression.
    // 3e (2026-10-15): hand-written schemas for lookup/combat/advance_world/create_campaign/start_session/get_entity,
    // take_turn description cut to the essentials, /build examples moved to help: 21_364 → 17_332. Budgets lock it.
    // take_turn's changes description now lists the authorable $type names (~650 chars) so a client without
    // skills can pick a valid verb; fields stay in skills / lookup. 17_500 → 18_200 (tools/list 18_146). Deliberate.
    private const int ToolListCharBudget = 18_200;
    // Raised from 13_000 for take_turn's includeCombatDetail parameter + descriptions:
    // deliberate surface growth, not a regression. Keep the tripwire tight — bump in 100s, not 1000s.
    // 13_100 → 13_200 for the same narrative wording.
    // 3e: /play 13_482 → 11_123, /build 12_455 → 10_099.
    // Phase 5: start_campaign_onboarding gained back (one bool), character_builder gained action=choose:
    // tools/list 17_332 → 17_466, /build 10_099 → 10_233.
    private const int PlayCharBudget = 11_200;
    private const int BuildCharBudget = 10_300;

    private static McpServerOptions BuildOptions(string? schemaMode = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Config(schemaMode));
        services.AddMcpServer().WithToolsFromAssembly(typeof(McpSchemaInstaller).Assembly);
        services.AddCampaignVaultToolSchemas();
        return services.BuildServiceProvider().GetRequiredService<IOptions<McpServerOptions>>().Value;
    }

    private static IConfiguration Config(string? schemaMode)
    {
        var values = new System.Collections.Generic.Dictionary<string, string?>();
        if (schemaMode is not null) values["CampaignVault:ToolSchemaMode"] = schemaMode;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    [Fact]
    public void ToolsList_StaysWithinBudget()
    {
        var tools = ToolProfiles.Listed(BuildOptions().ToolCollection!.Select(t => t.ProtocolTool));
        var json = JsonSerializer.Serialize(tools, McpJsonUtilities.DefaultOptions);

        output.WriteLine($"tools/list: {json.Length} chars, {tools.Count} tools");
        Assert.True(tools.Count >= 15, $"expected the full tool set, got {tools.Count}");
        Assert.True(json.Length <= ToolListCharBudget,
            $"tools/list grew to {json.Length} chars ({tools.Count} tools); budget {ToolListCharBudget}. " +
            string.Join(", ", tools.Select(t => $"{t.Name}={JsonSerializer.Serialize(t, McpJsonUtilities.DefaultOptions).Length}")));
    }

    // What tools/list sends: client-only tools (the character builder) are served but never listed.
    private static string Serialize(McpServerPrimitiveCollection<McpServerTool>? tools) =>
        JsonSerializer.Serialize(ToolProfiles.Listed(tools!.Select(t => t.ProtocolTool)), McpJsonUtilities.DefaultOptions);

    [Fact]
    public void ClientOnlyTools_AreServedOnBuild_ButNeverListed()
    {
        var all = BuildOptions().ToolCollection!;
        var build = ToolProfiles.Filter(all, ToolProfile.Build)!;

        Assert.Contains(all, t => t.ProtocolTool.Name == "character_builder");
        Assert.Contains(build, t => t.ProtocolTool.Name == "character_builder");
        Assert.DoesNotContain(ToolProfiles.Filter(all, ToolProfile.Play)!, t => t.ProtocolTool.Name == "character_builder");
        Assert.DoesNotContain(ToolProfiles.Listed(build.Select(t => t.ProtocolTool)), t => t.Name == "character_builder");
    }

    [Theory]
    [InlineData("/play", ToolProfile.Play, PlayCharBudget)]
    [InlineData("/build/", ToolProfile.Build, BuildCharBudget)]
    public void ProfileRoutes_ServeSmallerToolLists(string path, ToolProfile expected, int budget)
    {
        var all = BuildOptions().ToolCollection;
        var profile = ToolProfiles.FromPath(path);
        var json = Serialize(ToolProfiles.Filter(all, profile));

        output.WriteLine($"{path} tools/list: {json.Length} chars");
        Assert.Equal(expected, profile);
        Assert.True(json.Length <= budget, $"{path} tools/list is {json.Length} chars; budget {budget}.");
        Assert.True(json.Length < Serialize(all).Length);
    }

    [Fact]
    public void EveryTool_IsServedByPlayOrBuild_AndProfilesNameOnlyRealTools()
    {
        var names = BuildOptions().ToolCollection!.Select(t => t.ProtocolTool.Name).ToHashSet();

        Assert.DoesNotContain(names, n => !ToolProfiles.PlayTools.Contains(n) && !ToolProfiles.BuildTools.Contains(n));
        Assert.DoesNotContain(ToolProfiles.PlayTools.Concat(ToolProfiles.BuildTools), n => !names.Contains(n));
        Assert.Equal(ToolProfile.All, ToolProfiles.FromPath("/"));
        Assert.Null(ToolProfiles.Filter(null, ToolProfile.Play));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/play")]
    [InlineData("/build")]
    public void RetiredReferenceTools_AreGoneFromEveryProfile(string path)
    {
        var json = Serialize(ToolProfiles.Filter(BuildOptions().ToolCollection, ToolProfiles.FromPath(path)));

        Assert.DoesNotContain("\"get_rules_reference\"", json);
        Assert.DoesNotContain("\"get_commit_schema\"", json);
        Assert.DoesNotContain("\"get_help\"", json);
        Assert.Contains("\"lookup\"", json);
    }

    // D5: if TryGetPrimitive("take_turn") ever misses, the SDK ships TakeTurnRequest's reflection schema
    // (~4k chars of dead descriptions) and only the char budget would notice. Pin the installed one.
    [Fact]
    public void TakeTurn_InstalledSchema_IsTheHandBuiltStub()
    {
        var takeTurn = BuildOptions().ToolCollection!.First(t => t.ProtocolTool.Name == "take_turn").ProtocolTool.InputSchema;
        var changes = takeTurn.GetProperty("properties").GetProperty("request").GetProperty("properties").GetProperty("changes");

        Assert.Equal(TakeTurnSchemaBuilder.StubChangesDescription, changes.GetProperty("description").GetString());
        Assert.Equal(2, takeTurn.GetProperty("properties").EnumerateObject().Count());
    }

    // The hand-written schemas replace the reflection ones; the C# signatures still do the binding, so every
    // advertised property must be a real parameter, every required one non-optional, and nothing may be missing.
    [Fact]
    public void HandWrittenSchemas_MatchTheirMethods()
    {
        var tools = BuildOptions().ToolCollection!;
        foreach (var (name, schema) in McpSchemaInstaller.HandWrittenSchemas)
        {
            var tool = tools.First(t => t.ProtocolTool.Name == name);
            Assert.Equal(schema.GetRawText(), tool.ProtocolTool.InputSchema.GetRawText());

            var method = typeof(McpSchemaInstaller).Assembly.GetTypes()
                .SelectMany(t => t.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly))
                .Single(m => m.GetCustomAttributes(typeof(McpServerToolAttribute), false).Length > 0
                             && ToolNameOf(m) == name);
            var parameters = method.GetParameters().ToDictionary(p => p.Name!, StringComparer.Ordinal);

            var advertised = schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToList();
            Assert.All(advertised, p => Assert.True(parameters.ContainsKey(p), $"{name}: schema property '{p}' is not a parameter"));

            var required = schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()!).ToHashSet();
            foreach (var p in parameters.Values)
            {
                if (name == "end_session" && p.Name == "recapText") continue; // deprecated alias, deliberately hidden
                Assert.True(advertised.Contains(p.Name!), $"{name}: parameter '{p.Name}' is missing from the schema");
                if (!p.HasDefaultValue && !required.Contains(p.Name!) && !(name == "lookup" && p.Name == "campaignName"))
                    Assert.Fail($"{name}: '{p.Name}' has no default but is not required in the schema");
            }
        }
    }

    private static string ToolNameOf(System.Reflection.MethodInfo m)
    {
        var attr = (McpServerToolAttribute)m.GetCustomAttributes(typeof(McpServerToolAttribute), false)[0];
        return attr.Name ?? ToSnake(m.Name);
    }

    private static string ToSnake(string s) =>
        string.Concat(s.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

    // A stub that still ships $defs or an anyOf over every $type is a renamed dump, not a stub.
    [Fact]
    public void PlayTools_AreRealStubs()
    {
        var play = ToolProfiles.Filter(BuildOptions().ToolCollection, ToolProfile.Play)!;

        foreach (var tool in play.Select(t => t.ProtocolTool))
        {
            Assert.False(tool.InputSchema.TryGetProperty("$defs", out _), $"{tool.Name} on /play still has $defs");
        }

        var takeTurn = play.First(t => t.ProtocolTool.Name == "take_turn").ProtocolTool.InputSchema;
        var changeItem = takeTurn.GetProperty("properties").GetProperty("request")
            .GetProperty("properties").GetProperty("changes").GetProperty("items");
        Assert.False(changeItem.TryGetProperty("anyOf", out _));
        Assert.False(changeItem.TryGetProperty("oneOf", out _));
        Assert.Equal(["$type"], changeItem.GetProperty("properties").EnumerateObject().Select(p => p.Name));
    }

    [Theory]
    [InlineData("create_campaign", ToolProfile.Play, "unknown tool 'create_campaign' on /play; it is on /build (campaign setup).")]
    [InlineData("take_turn", ToolProfile.Build, "unknown tool 'take_turn' on /build; it is on /play (live play).")]
    [InlineData("get_rules_reference", ToolProfile.Play, "unknown tool 'get_rules_reference' on /play.")]
    public void UnknownToolMessage_IsOneDirectionalLine(string tool, ToolProfile profile, string expectedStart)
    {
        var available = ToolProfiles.Filter(BuildOptions().ToolCollection, profile)!
            .Select(t => t.ProtocolTool.Name).ToList();

        var message = ToolProfiles.UnknownToolMessage(tool, available);

        Assert.StartsWith(expectedStart, message);
        Assert.Contains("don't search for tools", message);
        Assert.DoesNotContain('\n', message);
        // Only this connector's tools, never the other profile's
        var other = profile == ToolProfile.Play ? "start_campaign_onboarding" : "recall_history";
        Assert.DoesNotContain(other, message);
    }

    [Fact]
    public void OutputSchemas_AreStubbed()
    {
        foreach (var tool in BuildOptions().ToolCollection!.Select(t => t.ProtocolTool))
        {
            if (tool.OutputSchema is { } schema)
            {
                Assert.Equal("{\"type\":\"object\"}", schema.GetRawText().Replace(" ", ""));
            }
        }
    }

    // Complete mode: nothing is trimmed. Every tool keeps the SDK's reflection schema (take_turn's anyOf over every
    // WorldChange $type with untruncated field descriptions), the hand-written stubs are not installed, and real
    // output schemas survive instead of the {"type":"object"} stub.
    [Fact]
    public void CompleteMode_KeepsReflectionSchemas_Untrimmed()
    {
        var stub = BuildOptions().ToolCollection!;
        var complete = BuildOptions("Complete").ToolCollection!;

        var takeTurn = complete.First(t => t.ProtocolTool.Name == "take_turn").ProtocolTool.InputSchema;
        var changeItem = takeTurn.GetProperty("properties").GetProperty("request")
            .GetProperty("properties").GetProperty("changes").GetProperty("items");
        var variants = changeItem.GetProperty("anyOf").EnumerateArray().ToList();
        var authorable = CommitSchemaModel.Variants.Where(v => !v.IsEngineOnly && v.ModeId is null).ToList();
        Assert.True(variants.Count >= authorable.Count, $"{variants.Count} variants advertised, {authorable.Count} authorable");

        // Descriptions are the [Description] text verbatim, not the tiered schema's truncated copies.
        var hp = CommitSchemaModel.Find("hp")!;
        var hpVariant = variants.First(v => v.GetProperty("properties").GetProperty("$type").GetProperty("const").GetString() == "hp");
        foreach (var field in hp.Fields.Where(f => f.Description is not null))
        {
            Assert.Equal(field.Description, hpVariant.GetProperty("properties").GetProperty(field.JsonName).GetProperty("description").GetString());
        }

        foreach (var (name, schema) in McpSchemaInstaller.HandWrittenSchemas)
        {
            var tool = complete.First(t => t.ProtocolTool.Name == name).ProtocolTool;
            Assert.NotEqual(schema.GetRawText(), tool.InputSchema.GetRawText());
        }

        var getConfig = complete.First(t => t.ProtocolTool.Name == "get_config").ProtocolTool;
        Assert.NotNull(getConfig.OutputSchema);
        Assert.True(getConfig.OutputSchema!.Value.TryGetProperty("properties", out _), "get_config lost its real output schema");

        var completeJson = Serialize(complete);
        var stubJson = Serialize(stub);
        output.WriteLine($"Complete tools/list: {completeJson.Length} chars (Stub: {stubJson.Length})");
        Assert.True(completeJson.Length > stubJson.Length * 5);
    }
}
