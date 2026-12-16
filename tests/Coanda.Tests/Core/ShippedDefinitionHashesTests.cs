using Coanda.Core.Definitions;

namespace Coanda.Tests.Core;

/// <summary>
/// Holds <see cref="ShippedDefinitionHashes"/> against the definitions the software, record, and evals modules
/// ship, as their definitions folders hold them, without starting a daemon.
/// </summary>
public sealed class ShippedDefinitionHashesTests
{
    [Fact]
    public void The_table_holds_exactly_one_entry_for_each_shipped_definition_naming_the_module_that_ships_it_and_the_hash_it_computes()
    {
        List<(string Module, ModuleDefinition Definition)> shipped =
        [
            .. SoftwareDefinitions.All.Select(d => (SoftwareDefinitions.Manifest.Name, d)),
            .. RecordDefinitions.All.Select(d => (RecordDefinitions.Manifest.Name, d)),
            .. EvalsDefinitions.All.Select(d => (EvalsDefinitions.Manifest.Name, d)),
        ];
        List<string> problems = [];

        foreach ((string module, ModuleDefinition definition) in shipped)
        {
            List<ShippedDefinitionHashes.Entry> entries = [.. ShippedDefinitionHashes.All.Where(e => e.Kind == definition.Kind && e.Name == definition.Name)];
            string? problem = entries switch
            {
                [] => $"the {module} module ships the {definition.Kind} '{definition.Name}', which has no entry",
                [_, _, ..] => $"the {definition.Kind} '{definition.Name}' has {entries.Count} entries",
                [{ Module: var named }] when named != module => $"the entry for the {definition.Kind} '{definition.Name}' names the {named} module, but the {module} module ships it",
                [{ Hash: var hash }] when hash != definition.ContentHash => $"the entry for the {definition.Kind} '{definition.Name}' holds {hash}, but the shipped definition hashes to {definition.ContentHash}",
                _ => null,
            };
            if (problem is not null)
            {
                problems.Add(problem);
            }
        }

        problems.AddRange(ShippedDefinitionHashes.All
            .Where(e => !shipped.Any(s => s.Definition.Kind == e.Kind && s.Definition.Name == e.Name))
            .Select(e => $"the entry for the {e.Kind} '{e.Name}' names no definition the {e.Module} module, or any other, ships"));

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }
}
