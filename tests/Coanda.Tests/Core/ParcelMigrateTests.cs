using Coanda.Core;
using Coanda.Core.Parcels;
using Coanda.Core.Parcels.Events;
using Coanda.Core.Types;

namespace Coanda.Tests.Core;

/// <summary>
/// The decider's migration: an open parcel no flow run holds moves onto the version of its type held now when its
/// current stage is a live stage of that version by name and every value it holds is of the kind that version
/// declares its field; only the version it keeps changes, and a parcel already at that version records nothing.
/// </summary>
public sealed class ParcelMigrateTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
    private static readonly GateSet Gates = GateSet.Shipped;

    private static readonly ParcelType Earlier = new()
    {
        Name = "chore",
        Stages = ["todo", "doing", "paused", "closed"],
        EntryStages = ["todo"],
        TerminalStage = "closed",
        Resolutions = ["completed"],
        PausedStage = "paused",
        Moves = new Dictionary<string, IReadOnlyList<string>> { ["todo"] = ["doing"] },
        Fields =
        [
            new FieldDeclaration { Name = "notes", Kind = FieldKinds.Text },
            new FieldDeclaration { Name = "steps", Kind = FieldKinds.TextList },
        ],
    };

    /// <summary>A later version that keeps every stage, declares 'notes' alike, drops 'steps', and adds a resolution.</summary>
    private static readonly ParcelType Later = Earlier with
    {
        Resolutions = ["completed", "dropped"],
        Fields = [new FieldDeclaration { Name = "notes", Kind = FieldKinds.Text }],
    };

    private static Parcel Created(ParcelType type) =>
        Parcel.Create(ParcelDecider.Create(type, Gates, "alpha", "Migrate me", null, "brian", Now));

    private static Parcel Doing()
    {
        Parcel parcel = Created(Earlier);
        parcel.Apply(ParcelDecider.SetField(Earlier, parcel, "notes", FieldValue.OfText("Kept."), "brian", Now));
        parcel.Apply(ParcelDecider.SetField(Earlier, parcel, "steps", FieldValue.OfItems("one"), "brian", Now));
        parcel.Apply(new ParcelRelationRecorded(parcel.Id, RelationKinds.BlockedBy, Ids.New(), null, "brian", Now));
        parcel.Apply(new ParcelClaimed(parcel.Id, Ids.New(), "brian", Now));
        parcel.Apply(ParcelDecider.Move(Earlier, Gates, parcel, "doing", "brian", Now));
        return parcel;
    }

    [Fact]
    public void An_open_parcel_moves_onto_the_version_held_now_and_keeps_its_stage_fields_relations_and_claims()
    {
        Parcel parcel = Doing();
        DateTimeOffset at = Now.AddMinutes(5);

        ParcelMigrated migrated = ParcelDecider.Migrate(Later, parcel, "pat", at) ?? throw new InvalidOperationException("Nothing was migrated.");

        Assert.Equal(new ParcelMigrated(parcel.Id, "chore", Earlier.Hash, Later.Hash, "pat", at), migrated);
        (string Stage, IReadOnlyDictionary<string, FieldValue> Fields, IReadOnlyList<ParcelRelation> Relations, IReadOnlyList<Guid> Claimants, string? Resolution) before =
            (parcel.Stage, parcel.Fields, parcel.Relations, parcel.Claimants, parcel.Resolution);
        parcel.Apply(migrated);

        Assert.Equal(Later.Hash, parcel.TypeHash);
        Assert.Equal(at, parcel.UpdatedAt);
        Assert.Equal(before, (parcel.Stage, parcel.Fields, parcel.Relations, parcel.Claimants, parcel.Resolution));

        // The value in 'steps', which the later version does not declare, is kept and refused nothing; moves now follow the later version.
        Assert.Equal(["one"], parcel.ValueOf("steps")?.Items);
        parcel.Apply(ParcelDecider.Close(Later, Gates, parcel, "dropped", "Not needed.", "pat", Now));
        Assert.Equal("dropped", parcel.Resolution);
    }

    [Fact]
    public void A_parcel_already_at_the_version_held_now_records_nothing()
    {
        Assert.Null(ParcelDecider.Migrate(Later, Created(Later), "pat", Now));
    }

    [Fact]
    public void A_closed_parcel_is_refused()
    {
        Parcel parcel = Created(Earlier);
        parcel.Apply(ParcelDecider.Close(Earlier, Gates, parcel, "completed", "Done.", "brian", Now));

        DomainException refused = Assert.Throws<DomainException>(() => ParcelDecider.Migrate(Later, parcel, "pat", Now));

        Assert.Equal($"Parcel {Ids.Short(parcel.Id)} is closed (completed); a closed parcel keeps the version of its type it closed under, and nothing migrates it.", refused.Message);
    }

    [Fact]
    public void A_parcel_a_live_flow_run_holds_is_refused_naming_the_flow_run_and_saying_to_stop_it_first()
    {
        Parcel parcel = Created(Earlier);
        Guid flowRun = Ids.New();
        parcel.Apply(new ParcelFlowRunAttached(parcel.Id, flowRun, Now));

        DomainException refused = Assert.Throws<DomainException>(() => ParcelDecider.Migrate(Later, parcel, "pat", Now));

        Assert.Equal(
            $"Parcel {Ids.Short(parcel.Id)} is held by flow run {Ids.Short(flowRun)}, and a parcel a live flow run holds is migrated by nobody; stop flow run {Ids.Short(flowRun)} (flow-run.stop) before migrating the parcel.",
            refused.Message);
    }

    [Fact]
    public void A_parcel_at_a_stage_the_version_held_now_does_not_have_is_refused_naming_the_stage_and_its_stages()
    {
        ParcelType renamed = Later with
        {
            Stages = ["todo", "working", "paused", "closed"],
            Moves = new Dictionary<string, IReadOnlyList<string>> { ["todo"] = ["working"] },
        };

        Parcel parcel = Doing();

        DomainException refused = Assert.Throws<DomainException>(() => ParcelDecider.Migrate(renamed, parcel, "pat", Now));

        Assert.Equal(
            $"Parcel {Ids.Short(parcel.Id)} is at stage 'doing', which 'chore@{renamed.Hash}', the version the project holds now, does not have; its stages are todo, working, paused, closed. A parcel migrates only onto a version that has its current stage by name.",
            refused.Message);
    }

    [Fact]
    public void A_parcel_at_the_terminal_stage_of_the_version_held_now_is_refused_naming_the_stage()
    {
        ParcelType ending = Later with
        {
            Stages = ["todo", "done", "paused", "doing"],
            TerminalStage = "doing",
            Moves = new Dictionary<string, IReadOnlyList<string>> { ["todo"] = ["done"] },
        };
        Parcel parcel = Doing();

        DomainException refused = Assert.Throws<DomainException>(() => ParcelDecider.Migrate(ending, parcel, "pat", Now));

        Assert.Equal(
            $"Parcel {Ids.Short(parcel.Id)} is at stage 'doing', which is the terminal stage of 'chore@{ending.Hash}', the version the project holds now; an open parcel there could only be closed, so it is not migrated.",
            refused.Message);
    }

    [Fact]
    public void A_value_held_in_a_field_the_version_held_now_declares_with_another_kind_is_refused_naming_the_field()
    {
        ParcelType retyped = Later with
        {
            Fields = [new FieldDeclaration { Name = "notes", Kind = FieldKinds.TextList }],
        };
        Parcel parcel = Doing();

        DomainException refused = Assert.Throws<DomainException>(() => ParcelDecider.Migrate(retyped, parcel, "pat", Now));

        Assert.Equal(
            $"Parcel {Ids.Short(parcel.Id)} holds a value of another kind than 'chore@{retyped.Hash}', the version the project holds now, declares its field: "
            + "field 'notes' holds a text, and the version declares it a list of text. A parcel migrates only onto a version that declares each field it holds a value in with that value's kind.",
            refused.Message);
    }
}
