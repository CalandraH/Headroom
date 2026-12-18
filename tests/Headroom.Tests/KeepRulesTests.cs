using System.Numerics;
using Headroom.Core;

namespace Headroom.Tests;

public class KeepTextTests
{
    [Fact]
    public void Every_rule_has_a_text_for_the_window()
    {
        foreach (var keep in Enum.GetValues<Keep>().Where(k => k != Keep.None))
            Assert.False(string.IsNullOrEmpty(KeepText.Of(keep)), keep.ToString());
        Assert.Equal("with the materia icon", KeepText.Of(Keep.MateriaIcon));
    }
}

public class AroundRuleTests
{
    private static bool[] Kept(float radius, params (float X, bool Anchor, bool Hidden)[] players) =>
        AroundRule.Kept(players.Select(p => new Vector3(p.X, 0, 0)).ToList(), players.Select(p => p.Anchor).ToList(),
            players.Select(p => p.Hidden).ToList(), radius);

    [Fact]
    public void Off_at_zero() => Assert.Equal([false, false], Kept(0f, (0, true, false), (1, false, false)));

    [Fact]
    public void Keeps_players_next_to_an_anchor_only() =>
        Assert.Equal([false, true, false], Kept(5f, (0, true, false), (4, false, false), (30, false, false)));

    [Fact]
    public void An_anchor_alone_isnt_kept_by_itself() => Assert.Equal([false], Kept(5f, (0, true, false)));

    [Fact]
    public void Two_anchors_keep_each_other() => Assert.Equal([true, true], Kept(5f, (0, true, false), (3, true, false)));

    [Fact]
    public void Doesnt_chain_through_the_crowd()
    {
        // Anchor at 0, a player at 4 (kept), one more at 8: only 4 yalms from the kept player, 8 from the anchor.
        Assert.Equal([false, true, false], Kept(5f, (0, true, false), (4, false, false), (8, false, false)));
    }

    [Fact]
    public void Visible_players_get_the_margin_hidden_ones_dont()
    {
        // 6 yalms away with a 5-yalm radius: within radius + 2 for a visible player, outside for a hidden one.
        Assert.Equal([false, true], Kept(5f, (0, true, false), (6, false, false)));
        Assert.Equal([false, false], Kept(5f, (0, true, false), (6, false, true)));
    }

    [Fact]
    public void No_anchors_keep_nobody() => Assert.Equal([false, false], Kept(20f, (0, false, false), (1, false, false)));
}

public class AlwaysListTests
{
    [Theory]
    [InlineData("Dj Name@Phoenix", "Dj Name@Phoenix", true)]
    [InlineData("dj name@phoenix", "Dj Name@Phoenix", true)]
    [InlineData("Dj Name", "Dj Name@Phoenix", true)]
    [InlineData("Dj Name", "Dj Name@Twintania", true)]
    [InlineData("Dj Name@Twintania", "Dj Name@Phoenix", false)]
    [InlineData("Dj", "Dj Name@Phoenix", false)]
    public void Matches_with_or_without_a_world(string entry, string key, bool expected) =>
        Assert.Equal(expected, AlwaysList.Matches([entry], key));

    [Fact]
    public void Remove_takes_the_full_key_and_a_bare_name()
    {
        var list = new List<string> { "Dj Name@Phoenix", "Dj Name", "Other Person@Phoenix", "Dj Name@Twintania" };
        Assert.Equal(2, AlwaysList.Remove(list, "Dj Name@Phoenix"));
        Assert.Equal(["Other Person@Phoenix", "Dj Name@Twintania"], list);
    }

    [Theory]
    [InlineData("  Some   One ", "Some One")]
    [InlineData("Some One @ Phoenix ", "Some One@Phoenix")]
    [InlineData("Some One@", "Some One")]
    [InlineData("@Phoenix", "")]
    [InlineData("   ", "")]
    [InlineData(null, "")]
    public void Clean(string? entry, string expected) => Assert.Equal(expected, AlwaysList.Clean(entry));

    [Theory]
    [InlineData(" DJ ", "DJ")]
    [InlineData("DJ   friday  night", "DJ friday night")]
    [InlineData("   ", "")]
    [InlineData(null, "")]
    [InlineData("a note that is far too long to keep", "a note that is far too l")]
    public void Clean_note(string? note, string expected) => Assert.Equal(expected, AlwaysList.CleanNote(note));

    [Fact]
    public void Notes_stay_only_with_entries_on_the_list()
    {
        var notes = new Dictionary<string, string> { ["dj name@phoenix"] = " DJ ", ["Gone@Phoenix"] = "DJ", ["Host"] = "  " };
        var clean = AlwaysList.CleanNotes(notes, ["Dj Name@Phoenix", "Host"]);
        Assert.Equal("DJ", Assert.Single(clean).Value);
        Assert.Equal("DJ", clean["Dj Name@Phoenix"]); // keyed without caring about case
    }

    [Fact]
    public void A_players_note_comes_from_their_entry_or_a_bare_name()
    {
        var notes = AlwaysList.CleanNotes(new Dictionary<string, string> { ["Dj Name"] = "DJ", ["Host@Phoenix"] = "host" }, ["Dj Name", "Host@Phoenix"]);
        Assert.Equal("DJ", AlwaysList.NoteFor(notes, "Dj Name@Twintania"));
        Assert.Equal("host", AlwaysList.NoteFor(notes, "host@phoenix"));
        Assert.Null(AlwaysList.NoteFor(notes, "Host@Twintania"));
    }
}
