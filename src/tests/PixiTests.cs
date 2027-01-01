using System.Text.Json.Nodes;
using Avalonia.Controls;
using Xunit;

namespace PipeDream.Tests;

/// <summary>
/// Custom sprites, phase 1 (reference/PIXI_PORT.md): PIXI's JSON and .cfg read into one model and
/// written back as JSON PIXI reads, a PIXI folder imported into the project, and the session's
/// library and slot operations. No insertion yet.
/// </summary>
public class PixiTests
{
    /// <summary>A config in PIXI's JSON shape, with something in every part.</summary>
    private const string Json = """
        {
          "$1656": { "Object Clipping": 3, "Can be jumped on": true, "Dies when jumped on": false,
                     "Hop in/kick shell": false, "Disappears in cloud of smoke": true },
          "$1662": { "Sprite Clipping": 20, "Use shell as death frame": false, "Fall straight down when killed": true },
          "$166E": { "Use second graphics page": true, "Palette": 5, "Disable fireball killing": false,
                     "Disable cape killing": false, "Disable water splash": true, "Don't interact with Layer 2": false },
          "$167A": { "Don't disable cliping when starkilled": true, "Invincible to star/cape/fire/bounce blk.": false,
                     "Process when off screen": true, "Don't change into shell when stunned": false,
                     "Can't be kicked like shell": false, "Process interaction with Mario every frame": false,
                     "Gives power-up when eaten by yoshi": false, "Don't use default interaction with Mario": true },
          "$1686": { "Inedible": true, "Stay in Yoshi's mouth": false, "Weird ground behaviour": false,
                     "Don't interact with other sprites": false, "Don't change direction if touched": false,
                     "Don't turn into coin when goal passed": false, "Spawn a new sprite": false, "Don't interact with objects": false },
          "$190F": { "Make platform passable from below": false, "Don't erase when goal passed": false,
                     "Can't be killed by sliding": false, "Takes 5 fireballs to kill": false,
                     "Can be jumped on with upwards Y speed": false, "Death frame two tiles high": false,
                     "Don't turn into a coin with silver POW": false, "Don't get stuck in walls (carryable sprites)": true },
          "AsmFile": "thing.asm",
          "ActLike": 54,
          "Type": 1,
          "Extra Property Byte 1": 1,
          "Extra Property Byte 2": 128,
          "Additional Byte Count (extra bit clear)": 2,
          "Additional Byte Count (extra bit set)": 4,
          "Map16": "AQIDBAUGBwg=",
          "Displays": [
            { "X": 0, "Y": 1, "Description": "Thing", "ExtraBit": false,
              "Tiles": [ { "X offset": -8, "Y offset": 0, "map16 tile": 768 }, { "X offset": 8, "Y offset": 0, "map16 tile": 33561 } ],
              "GFXInfo": { "1": { "Value": 18, "Separate": true } }, "DisplayText": "", "UseText": false },
            { "X": 0, "Y": 0, "Description": "Thing, set", "ExtraBit": true, "Tiles": [],
              "GFXInfo": {}, "DisplayText": "THING", "UseText": true }
          ],
          "Collection": [ { "Name": "Thing", "ExtraBit": false, "Extra Property Byte 1": 7, "Extra Property Byte 2": 9 } ],
          "DisplayType": "XY"
        }
        """;

    [Fact]
    public void a_json_config_reads_every_part()
    {
        var c = PixiConfig.Parse(Json);
        Assert.Equal((1, 0x36, "thing.asm"), (c.Type, c.ActLike, c.AsmFile));
        Assert.Equal([0x93, 0x94, 0x4B, 0x85, 0x01, 0x80], c.Tweak);
        Assert.Equal((1, 0x80, 2, 4), (c.Prop1, c.Prop2, c.ExtraBytes, c.ExtraBytesSet));
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8], c.Map16);
        Assert.Equal(2, c.Displays.Count);
        var d = c.Displays[0];
        Assert.Equal((0, 1, "Thing", false), (d.X, d.Y, d.Description, d.ExtraBit));
        // Bit 15 of a tile number is the older spelling of Translucent.
        Assert.Equal([new(-8, 0, 0x300), new(8, 0, 0x319, true)], d.Tiles);
        Assert.Equal((18, true), d.Gfx[1]);
        Assert.Null(d.Gfx[0]);
        Assert.True(c.Displays[1].UseText);
        Assert.Equal("THING", c.Displays[1].Text);
        Assert.Equal("Thing", c.Collection[0].Name);
        Assert.Equal([7, 9, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], c.Collection[0].Bytes);   // missing bytes are 0, as PIXI
    }

    [Fact]
    public void written_json_reads_back_the_same()
    {
        var c = PixiConfig.Parse(Json);
        string written = c.ToJson();
        var back = PixiConfig.Parse(written);
        Assert.Equal(written, back.ToJson());
        Assert.Equal(c.Tweak, back.Tweak);
        Assert.Equal(c.Displays[0].Tiles, back.Displays[0].Tiles);
        // PIXI's names reach the file unescaped, apostrophes and all, since PIXI reads them by name.
        Assert.Contains("\"Don't interact with Layer 2\": false", written);
        Assert.Contains("\"Translucent\": true", written);
    }

    [Fact]
    public void the_extension_byte_display_type_reads_index_and_value()
    {
        string json = Json.Replace("\"DisplayType\": \"XY\"", "\"DisplayType\": \"ExByte\"")
                          .Replace("\"X\": 0, \"Y\": 1", "\"Index\": 1, \"Value\": 66")
                          .Replace("\"X\": 0, \"Y\": 0", "\"Index\": 1, \"Value\": 0");
        var c = PixiConfig.Parse(json);
        Assert.True(c.DisplayByExtraByte);
        Assert.Equal((1, 66), (c.Displays[0].X, c.Displays[0].Y));
        Assert.Contains("\"Index\": 1", c.ToJson());
        Assert.Contains("unknown DisplayType", Assert.Throws<FormatException>(() => PixiConfig.Parse(Json.Replace("\"XY\"", "\"ZZ\""))).Message);
    }

    [Fact]
    public void a_config_missing_what_pixi_requires_is_refused_by_name()
    {
        var e = Assert.Throws<FormatException>(() => PixiConfig.Parse(Json.Replace("\"ActLike\": 54,", "")));
        Assert.Contains("\"ActLike\"", e.Message);
        Assert.Contains("not valid JSON", Assert.Throws<FormatException>(() => PixiConfig.Parse("{")).Message);
        // A tweak (type 0) has no code, so PIXI does not ask it for the code's settings.
        var tweak = PixiConfig.Parse("""{ "Type": 0, "ActLike": 2 }""");
        Assert.Equal((0, 2), (tweak.Type, tweak.ActLike));
    }

    /// <summary>Each value of a config and of an overworld sprite's look, swapped for one of every other type: it
    /// reads, or the message says what is wrong, naming the key it is wrong at.</summary>
    [Fact]
    public void json_of_the_wrong_types_is_refused_by_what_is_wrong()
    {
        string look = Overworld.SpriteLookTemplate;
        foreach (var (text, parse) in new (string, Action<string>)[] { (Json, t => PixiConfig.Parse(t)), (look, t => Overworld.ParseSpriteLook(t)) })
            foreach (string bad in (string[])["null", "true", "7", "1.5", "99999999999", "1e400", "\"x\"", "\"\\ud800\"", "[]", "[1]", "[null]", "{}", "{\"\\ud800\": 1}"])
            {
                int places = 0;
                // Every value, by where it stands in the parsed text: "" is the whole of it.
                void Swap(JsonNode node, Func<string> whole, Action<JsonNode?> put, string key)
                {
                    places++;
                    put("@@@");
                    string json = whole().Replace("\"@@@\"", bad);
                    put(node);
                    var e = Record.Exception(() => parse(json));
                    Assert.True(e is null || e.GetType() == typeof(FormatException) && !e.Message.Contains("identified items") && !e.Message.Contains("requested operation"),
                                $"{key} = {bad}: {e?.GetType().Name} {e?.Message}");
                    if (node is JsonObject o)
                        foreach (var (k, v) in o.ToList()) Swap(v!, whole, n => o[k] = n, k);
                    if (node is JsonArray a)
                        for (int i = 0; i < a.Count; i++) { int at = i; Swap(a[i]!, whole, n => a[at] = n, $"{key}[{i}]"); }
                }
                var root = JsonNode.Parse(text)!;
                JsonNode? top = root;
                Swap(root, () => top!.ToJsonString(), n => top = n, "");
                Assert.True(places > 10);
            }
        string Wrong(string from, string to) => Assert.Throws<FormatException>(() => PixiConfig.Parse(Json.Replace(from, to))).Message;
        Assert.Contains("\"ActLike\"", Wrong("\"ActLike\": 54", "\"ActLike\": \"54\""));
        Assert.Contains("\"AsmFile\"", Wrong("\"thing.asm\"", "12"));
        Assert.Contains("\"Palette\"", Wrong("\"Palette\": 5", "\"Palette\": 5.5"));
        Assert.Contains("\"Map16\"", Wrong("\"AQIDBAUGBwg=\"", "3"));
        Assert.Contains("\"Displays\"", Wrong("\"Displays\": [", "\"Displays\": 1, \"Else\": ["));
        Assert.Contains("\"Extra Property Byte 1\"", Wrong("\"Extra Property Byte 1\": 7", "\"Extra Property Byte 1\": 99999999999"));
        Assert.Contains("not an object", Assert.Throws<FormatException>(() => PixiConfig.Parse("[]")).Message);
        Assert.Contains("\"palette\"", Assert.Throws<FormatException>(() => Overworld.ParseSpriteLook(look.Replace("\"palette\": 0", "\"palette\": 0.5"))).Message);
        Assert.Throws<FormatException>(() => PixiConfig.Parse("\ud800"));                                // text that is not even text
        Assert.Throws<FormatException>(() => Overworld.ParseSpriteLook("\ud800"));
    }

    [Fact]
    public void a_folder_with_an_unreadable_config_imports_the_rest()
    {
        string dir = PixiFolder();
        File.WriteAllText(Path.Combine(dir, "sprites", "thing.json"), "[1, 2]");
        var f = PixiImport.ReadFolder(dir);
        Assert.Equal(["bullets", "hammer", "puff", "sparkle", "walker"], f.Sprites.Keys.Order());
        Assert.Contains(f.Problems, p => p.StartsWith("sprites/thing.json: ") && p.Contains("not an object"));
    }

    [Fact]
    public void a_cfg_converts_line_for_line()
    {
        var c = PixiConfig.FromCfg("01\n36\n\n93 94 4B 85 01 80\n01 80\nthing.asm\n2:4\n", "thing");
        Assert.Equal((1, 0x36, "thing.asm"), (c.Type, c.ActLike, c.AsmFile));
        Assert.Equal([0x93, 0x94, 0x4B, 0x85, 0x01, 0x80], c.Tweak);
        Assert.Equal((1, 0x80, 2, 4), (c.Prop1, c.Prop2, c.ExtraBytes, c.ExtraBytesSet));
        Assert.Equal(["thing (extra bit clear)", "thing (extra bit set)"], c.Collection.Select(e => e.Name));
        Assert.True(c.Collection[1].ExtraBit);
        Assert.Equal(c.Tweak, PixiConfig.Parse(c.ToJson()).Tweak);

        // An old sprite_tool .cfg ends in one number, which PIXI reads as no extra bytes.
        Assert.Equal((0, 0), (PixiConfig.FromCfg("1\n36\n0 0 0 0 0 0\n0 0\nx.asm\n2\n", "x") is var o ? (o.ExtraBytes, o.ExtraBytesSet) : default));
        Assert.Contains("00-0C", Assert.Throws<FormatException>(() => PixiConfig.FromCfg("1\n36\n0 0 0 0 0 0\n0 0\nx.asm\n0D:0\n", "x")).Message);
        Assert.Contains("six bytes", Assert.Throws<FormatException>(() => PixiConfig.FromCfg("1\n36\n0 0\n0 0\nx.asm\n", "x")).Message);
    }

    [Fact]
    public void slots_are_the_ranges_pixi_runs()
    {
        Assert.Equal("sprite", PixiImport.SlotKind("00"));
        Assert.Equal("sprite", PixiImport.SlotKind("BF"));
        Assert.Equal("shooter", PixiImport.SlotKind("C0"));
        Assert.Equal("generator", PixiImport.SlotKind("DF"));
        Assert.Null(PixiImport.SlotKind("E0"));                  // PIXI runs nothing custom there
        Assert.Equal("sprite", PixiImport.SlotKind("105:B0"));
        Assert.Null(PixiImport.SlotKind("105:A0"));              // per-level is B0-BF only
        Assert.Null(PixiImport.SlotKind("200:B0"));
        Assert.Equal("105:B0", PixiImport.NormalSlot("105:b0"));
        Assert.Equal("0A", PixiImport.NormalSlot(" a "));
        Assert.Null(PixiImport.NormalSlot("zz"));
        // The ASM-only kinds are numbered in lists of their own; cluster and smoke numbers keep
        // bit 7 for a flag, so their lists stop short of it.
        Assert.Equal("cluster", PixiImport.SlotKind("cluster 00"));
        Assert.Equal("extended", PixiImport.SlotKind("Extended 7F"));
        Assert.Null(PixiImport.SlotKind("cluster 80"));
        Assert.Null(PixiImport.SlotKind("cluster 77"));
        Assert.Equal("cluster", PixiImport.SlotKind("cluster 76"));
        Assert.Equal("minorextended", PixiImport.SlotKind("MinorExtended 7F"));
        Assert.Null(PixiImport.SlotKind("smoke 7A"));
        Assert.Equal("score 05", PixiImport.NormalSlot("SCORE 5"));
        Assert.Equal("extended 0A", PixiImport.NormalSlot(" EXTENDED  a "));
    }

    /// <summary>A PIXI folder with a json and a cfg sprite, a per-level line, a shooter, a cluster
    /// and an extended sprite, a smoke sprite, a section PIXI does not have, a broken line and the
    /// shared files.</summary>
    private static string PixiFolder()
    {
        string dir = Directory.CreateTempSubdirectory("pipedream-pixi-").FullName;
        void Put(string path, string text)
        {
            string full = Path.Combine(dir, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }
        Put("list.txt", """
            ; my sprites
            00 thing.json
            01 thing.json        ; the same sprite in two slots
            105:B0 walker.cfg display
            C0 bullets.cfg
            zz nope.json
            CLUSTER:
            00 sparkle.asm
            EXTENDED:
            03 hammer.asm
            SMOKE:
            00 puff.asm
            CONFETTI:
            00 nope.asm
            SPRITE:
            02 gone.json
            """);
        Put("sprites/thing.json", Json);
        Put("sprites/thing.asm", "print \"INIT \",pc\nRTL\nincsrc thing_tables.asm\n");
        Put("sprites/thing_tables.asm", "db 1,2,3\n");
        Put("sprites/walker.cfg", "1\n36\n0 0 0 0 0 0\n0 0\nwalker.asm\n0:0\n");
        Put("sprites/walker.asm", "; walker\n");
        Put("shooters/bullets.cfg", "2\n0\n0 0 0 0 0 0\n0 0\nbullets.asm\n0:0\n");
        Put("shooters/bullets.asm", "; bullets\n");
        Put("routines/GetDrawInfo.asm", "; routine\n");
        Put("routines/Spawn/Smoke.asm", "; nested routine\n");
        Put("asm/ExtraDefines/mine.asm", "!x = 1\n");
        Put("sprites/_header.asm", "; sprite header\n");
        Put("cluster/sparkle.asm", "print \"MAIN \",pc\nRTL\n");
        Put("cluster/_header.asm", "; cluster header\n");
        Put("extended/hammer.asm", "print \"MAIN \",pc\nRTL\n");
        Put("misc_sprites/smoke/puff.asm", "print \"MAIN \",pc\nRTL\n");
        Put("misc_sprites/smoke/_header.asm", "; smoke header\n");
        return dir;
    }

    [Fact]
    public void a_pixi_folder_reads_its_sprites_slots_and_shared_files()
    {
        var f = PixiImport.ReadFolder(PixiFolder());

        Assert.Equal(["bullets", "hammer", "puff", "sparkle", "thing", "walker"], f.Sprites.Keys.Order());
        Assert.Equal("smoke", f.Sprites["puff"].Kind);
        Assert.Equal("shooter", f.Sprites["bullets"].Kind);
        Assert.Equal("cluster", f.Sprites["sparkle"].Kind);
        Assert.Equal("", f.Sprites["sparkle"].Config);                       // ASM alone
        Assert.Equal("extended", f.Sprites["hammer"].Kind);
        Assert.Equal("db 1,2,3\n", System.Text.Encoding.UTF8.GetString(f.Sprites["thing"].Files["thing_tables.asm"]));
        Assert.Equal(new Dictionary<string, string>
        {
            ["00"] = "thing", ["01"] = "thing", ["105:B0"] = "walker", ["C0"] = "bullets", ["cluster 00"] = "sparkle", ["extended 03"] = "hammer", ["smoke 00"] = "puff",
        }, f.Slots);
        // Stored as JSON, whatever it came in as.
        Assert.Equal(["walker (extra bit clear)", "walker (extra bit set)"], PixiConfig.Parse(f.Sprites["walker"].Config).Collection.Select(c => c.Name));
        Assert.Equal(["cluster/_header.asm", "ExtraDefines/mine.asm", "misc_sprites/smoke/_header.asm", "routines/GetDrawInfo.asm", "routines/Spawn/Smoke.asm", "sprites/_header.asm"], f.Files.Keys.Order());

        Assert.Contains(f.Problems, p => p.Contains("line 6") && p.Contains("zz nope.json"));
        Assert.Contains(f.Problems, p => p.StartsWith("sprites/gone.json:"));
        Assert.Contains(f.Problems, p => p.StartsWith("1 line(s) skipped under sections that are not PIXI's"));
    }

    /// <summary>A file name in list.txt is the rest of its line up to the extension, spaces and all; what may
    /// follow is display or nodisplay.</summary>
    [Fact]
    public void a_listed_file_name_may_have_spaces()
    {
        string dir = Directory.CreateTempSubdirectory("pipedream-pixi-").FullName;
        void Put(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(dir, path))!); File.WriteAllText(Path.Combine(dir, path), text); }
        string cfg = "1\n36\n0 0 0 0 0 0\n0 0\nc d.asm\n0:0\n";
        Put("sprites/My Sprite.json", Json.Replace("thing.asm", "c d.asm"));
        Put("sprites/c d.asm", "; c d\n");
        Put("sprites/my folder/a b.cfg", cfg);
        Put("sprites/my folder/c d.asm", "; c d in my folder\n");
        Put("sprites/plain.CFG", cfg);
        Put("sprites/on display.cfg", cfg);
        Put("cluster/a spark.asm", "; spark\n");
        Put("list.txt", string.Join("\n",
            "1A My Sprite.json",
            "1B my folder/a b.cfg display",
            "1C \t  plain.CFG\tnodisplay  ; a comment",
            "105:B0\ton display.cfg",
            "1D My Sprite.json display",
            "1E plain.CFG twice",
            "1F plain.txt",
            "20",
            "CLUSTER:",
            "00   a spark.asm",
            "01 a spark.asm.bak"));

        var f = PixiImport.ReadFolder(dir);

        Assert.Equal(new Dictionary<string, string>
        {
            ["1A"] = "My Sprite", ["1B"] = "my folder/a b", ["1C"] = "plain", ["105:B0"] = "on display", ["1D"] = "My Sprite", ["cluster 00"] = "a spark",
        }, f.Slots);
        Assert.Equal("; c d in my folder\n", f.Sprites["my folder/a b"].Source);
        Assert.Equal(["line 6: \"1E plain.CFG twice\"", "line 7: \"1F plain.txt\"", "line 8: \"20\"", "line 11: \"01 a spark.asm.bak\""],
                     f.Problems.Select(p => p["Sprite assignments, ".Length..p.IndexOf(" is not")]));
    }

    /// <summary>
    /// A sprite may include from anywhere in the PIXI folder it came in, and what that includes comes too. Nothing
    /// outside it is read, by "../", by an absolute path or through a link, whether the folder or one file is imported.
    /// </summary>
    [Fact]
    public void a_sprites_files_come_from_its_pixi_folder_and_nowhere_else()
    {
        string top = Directory.CreateTempSubdirectory("pipedream-pixi-").FullName, dir = Path.Combine(top, "pixi");
        void Put(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(top, path))!); File.WriteAllText(Path.Combine(top, path), text); }
        string Cfg(string asm) => $"1\n36\n0 0 0 0 0 0\n0 0\n{asm}\n0:0\n";
        Put("secret.asm", "; secret\n");
        Put("other/secret.asm", "; secret\n");
        Put("other/inner/x.asm", "; secret\n");
        Put("pixi/sprites/mine/thing.cfg", Cfg("thing.asm"));
        Put("pixi/sprites/mine/thing.asm", $"""
            incsrc "../../shared/a.asm"
            incsrc "..\lib\b.asm"
            incsrc ../mine/own.asm
            incsrc "../../../secret.asm"
            incsrc "{dir}/shared/a.asm"
            """);
        Put("pixi/shared/a.asm", "tab: incbin deep/t.bin : incsrc \"../sprites/lib/b.asm\"\nincsrc ../../secret.asm\n");
        Put("pixi/shared/deep/t.bin", "t");
        Put("pixi/sprites/lib/b.asm", "; b\n");
        Put("pixi/sprites/mine/own.asm", "; own\n");
        Put("pixi/misc_sprites/smoke/puff.asm", "incsrc \"../../shared/deep/t.bin\"\nincsrc ../../../secret.asm\n");
        Put("pixi/sprites/away.cfg", Cfg("../../secret.asm"));
        Put("pixi/list.txt", "00 mine/thing.cfg\n01 away.cfg\nSMOKE:\n00 puff.asm\n01 ../../../secret.asm\n");
        List<string> notFound = ["../../../secret.asm", $"{dir.Replace('\\', '/')}/shared/a.asm", "../../secret.asm"];
        List<string> found = ["../../shared/a.asm", "../../shared/deep/t.bin", "../../sprites/lib/b.asm", "../lib/b.asm", "../mine/own.asm"];   // b.asm by both its names
        if (!OperatingSystem.IsWindows())                                         // where making a link takes a privilege
        {
            string mine = Path.Combine(dir, "sprites", "mine");
            File.CreateSymbolicLink(Path.Combine(mine, "link.asm"), "../../../secret.asm");
            Directory.CreateSymbolicLink(Path.Combine(dir, "shared", "away"), Path.Combine(top, "other", "inner"));
            // By its text this one stays in the folder; the system goes up from where "away" leads.
            File.CreateSymbolicLink(Path.Combine(mine, "hop.asm"), "../../shared/away/../secret.asm");
            File.CreateSymbolicLink(Path.Combine(mine, "within.asm"), Path.Combine(mine, "own.asm"));
            File.AppendAllText(Path.Combine(mine, "thing.asm"), "\nincsrc link.asm\nincsrc ../../shared/away/x.asm\nincsrc hop.asm\nincsrc within.asm\n");
            notFound.InsertRange(2, ["link.asm", "../../shared/away/x.asm", "hop.asm"]);
            found.Add("within.asm");
        }

        var f = PixiImport.ReadFolder(dir);

        Assert.Equal(["mine/thing", "puff"], f.Sprites.Keys.Order());
        Assert.Equal(found, f.Sprites["mine/thing"].Files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["../../shared/deep/t.bin"], f.Sprites["puff"].Files.Keys);
        Assert.Equal(["mine/thing: not found beside it: " + string.Join(", ", notFound),
                      "sprites/away.cfg: its ASM file ../../secret.asm is not beside it",
                      "puff: not found beside it: ../../../secret.asm",
                      "misc_sprites/smoke/../../../secret.asm: it is outside the PIXI folder"], f.Problems);

        var one = PixiImport.ReadSprite(Path.Combine(dir, "sprites", "mine", "thing.cfg"), "sprite", out var missing);
        Assert.Equal(found, one.Files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(notFound, missing);
        one = PixiImport.ReadSprite(Path.Combine(dir, "misc_sprites", "smoke", "puff.asm"), "smoke", out missing);
        Assert.Equal(["../../shared/deep/t.bin"], one.Files.Keys);

        // Without list.txt or routines/, the folder above sprites/ is any folder, and not the sprite's to read.
        File.Delete(Path.Combine(dir, "list.txt"));
        one = PixiImport.ReadSprite(Path.Combine(dir, "misc_sprites", "smoke", "puff.asm"), "smoke", out missing);
        Assert.Empty(one.Files);
        Directory.CreateDirectory(Path.Combine(dir, "routines"));
        one = PixiImport.ReadSprite(Path.Combine(dir, "misc_sprites", "smoke", "puff.asm"), "smoke", out missing);
        Assert.Single(one.Files);

        // The shared files have the same limit.
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Path.Combine(dir, "routines", "Leak.asm"), Path.Combine(top, "secret.asm"));
            f = PixiImport.ReadFolder(dir);
            Assert.Empty(f.Files);
            Assert.Contains("routines/Leak.asm: it is outside the PIXI folder", f.Problems);
        }

        // ".." after a link goes up from the link's own place, for the check and for the read.
        if (!OperatingSystem.IsWindows())
        {
            Put("pixi/shared/secret.asm", "; not the secret\n");
            Put("pixi/sprites/up.cfg", Cfg("../shared/away/../secret.asm"));
            one = PixiImport.ReadSprite(Path.Combine(dir, "sprites", "up.cfg"), "sprite", out missing);
            Assert.Equal("; not the secret\n", one.Source);
        }

        // list.txt too: one that links away is not read, and the sprites come in without slots.
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Path.Combine(dir, "list.txt"), Path.Combine(top, "secret.asm"));
            f = PixiImport.ReadFolder(dir);
            Assert.Contains("list.txt: it is outside the PIXI folder", f.Problems);
            Assert.DoesNotContain(f.Problems, p => p.Contains("; secret"));
            Assert.Empty(f.Slots);
            Assert.Contains("mine/thing", f.Sprites.Keys);

            // A backslash in a folder's name makes no folder of it.
            Put("pack/list.txt", "");
            Put("pack/secret.asm", "; secret\n");
            Put("pack/sprites\\custom/a.cfg", Cfg("a.asm"));
            Put("pack/sprites\\custom/a.asm", "incsrc ../secret.asm\n");
            Assert.Empty(PixiImport.ReadSprite(Path.Combine(top, "pack", "sprites\\custom", "a.cfg"), "sprite", out missing).Files);
            Assert.Equal(["../secret.asm"], missing);
        }

        // In no folder of PIXI's, a sprite has its own folder only.
        Put("loose/mine/thing.asm", "incsrc ../a.asm\nincsrc ../mine/b.asm\n");
        Put("loose/a.asm", "");
        Put("loose/mine/b.asm", "");
        one = PixiImport.ReadSprite(Path.Combine(top, "loose", "mine", "thing.asm"), "cluster", out missing);
        Assert.Equal(["../mine/b.asm"], one.Files.Keys);
        Assert.Equal(["../a.asm"], missing);
    }

    /// <summary>A link that leads to itself or to nothing, one with a backslash in its name, and a file that may not
    /// be read each cost their own sprite or file, and the rest of the folder comes in.</summary>
    [Fact]
    public void a_bad_file_does_not_stop_the_folder()
    {
        if (OperatingSystem.IsWindows()) return;
        string top = Directory.CreateTempSubdirectory("pipedream-pixi-").FullName, dir = Path.Combine(top, "pixi");
        string At(string path) { path = Path.Combine(dir, path); Directory.CreateDirectory(Path.GetDirectoryName(path)!); return path; }
        void Put(string path, string text) => File.WriteAllText(At(path), text);
        File.WriteAllText(Path.Combine(top, "secret.asm"), "; secret\n");
        Put("list.txt", "00 good.cfg\n01 locked.cfg\n02 loop.cfg\n03 nul.json\n04 n\0l.json\n");
        Put("sprites/nul.json", PixiConfig.FromCfg("1\n36\n0 0 0 0 0 0\n0 0\nn?l.asm\n0:0\n", "nul").ToJson().Replace("n?l.asm", "n\\u0000l.asm"));
        Put("routines/closed/Shut.asm", "");
        foreach (string s in (string[])["good", "locked", "loop"]) Put($"sprites/{s}.cfg", $"1\n36\n0 0 0 0 0 0\n0 0\n{s}.asm\n0:0\n");
        Put("sprites/good.asm", "incsrc round.asm\nincsrc gone.asm\nincsrc \"back\\slash.asm\"\n");
        Put("sprites/locked.asm", "");
        Put("routines/Fine.asm", "");
        Put("routines/Locked.asm", "");
        File.CreateSymbolicLink(At("sprites/round.asm"), "round.asm");
        File.CreateSymbolicLink(At("sprites/gone.asm"), "nothing.asm");
        File.CreateSymbolicLink(At("sprites/loop.asm"), "loop.asm");
        File.CreateSymbolicLink(At("routines/a\\b.asm"), "../../secret.asm");
        File.SetUnixFileMode(Path.Combine(dir, "routines", "closed"), UnixFileMode.None);
        File.SetUnixFileMode(At("sprites/locked.asm"), UnixFileMode.None);
        File.SetUnixFileMode(At("routines/Locked.asm"), UnixFileMode.None);
        if (Environment.IsPrivilegedProcess) return;                              // may read them all the same

        var f = PixiImport.ReadFolder(dir);
        File.SetUnixFileMode(Path.Combine(dir, "routines", "closed"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        Assert.Equal(["good"], f.Sprites.Keys);
        Assert.Equal(["routines/Fine.asm"], f.Files.Keys);
        Assert.Equal(8, f.Problems.Count);
        Assert.StartsWith("good: not found beside it: round.asm, gone.asm, back/slash.asm", f.Problems[0]);
        Assert.StartsWith("sprites/locked.cfg: Access to the path", f.Problems[1]);
        Assert.Equal("sprites/loop.cfg: its ASM file loop.asm is not beside it", f.Problems[2]);
        Assert.StartsWith("sprites/nul.json: its ASM file n", f.Problems[3]);
        Assert.StartsWith("sprites/n\0l.json: ", f.Problems[4]);
        Assert.Contains(f.Problems, p => p.StartsWith("routines/closed/: Access to the path"));
        Assert.Contains("routines/a\\b.asm: it is outside the PIXI folder", f.Problems);
        Assert.Contains(f.Problems, p => p.StartsWith("routines/Locked.asm: Access to the path"));
    }

    /// <summary>A locked folder, one that links out of the PIXI folder and ones that link back to themselves are
    /// passed over, and every other folder is read, with list.txt or without.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void a_bad_folder_does_not_stop_the_others(bool listed)
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess) return;
        string top = Directory.CreateTempSubdirectory("pipedream-pixi-").FullName, dir = Path.Combine(top, "pixi");
        void Put(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(top, path))!); File.WriteAllText(Path.Combine(top, path), text); }
        Put("private/Name.asm", "");
        if (listed) Put("pixi/list.txt", "CLUSTER:\n00 a/x.asm\n01 z/x.asm\n");
        foreach (string root in (string[])["routines", "cluster"])
        {
            foreach (string folder in (string[])["a", "closed", "m/deep", "z"]) Put($"pixi/{root}/{folder}/x.asm", "");
            foreach (string loop in (string[])["left", "right"]) Directory.CreateSymbolicLink(Path.Combine(dir, root, loop), ".");
            Directory.CreateSymbolicLink(Path.Combine(dir, root, "out"), Path.Combine(top, "private"));
            Directory.CreateSymbolicLink(Path.Combine(dir, root, "same"), "z");
            File.SetUnixFileMode(Path.Combine(dir, root, "closed"), UnixFileMode.None);
        }

        var f = PixiImport.ReadFolder(dir);
        foreach (string root in (string[])["routines", "cluster"])
            File.SetUnixFileMode(Path.Combine(dir, root, "closed"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        string[] all = ["a/x", "m/deep/x", "same/x", "z/x"];
        Assert.Equal(all.Select(x => $"routines/{x}.asm"), f.Files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(listed ? ["a/x", "z/x"] : all, f.Sprites.Keys.Order(StringComparer.Ordinal));
        Assert.Contains("routines/out/: it is outside the PIXI folder", f.Problems);
        Assert.Contains(f.Problems, p => p.StartsWith("routines/closed/: Access to the path"));
        Assert.DoesNotContain(f.Problems, p => p.Contains("Name"));
    }

    [Fact]
    public void sprites_slots_and_shared_files_round_trip_through_the_project_file()
    {
        var data = new ProjectFile();
        data.Sprites["thing"] = new() { Kind = "shooter", Config = Json, Source = "; asm\n", Files = { ["t.bin"] = [0, 0xFF] } };
        data.SpriteSlots["105:B0"] = "thing";
        data.PixiFiles["routines/GetDrawInfo.asm"] = "; r\n";

        var back = ProjectFile.FromJson(data.ToJson());

        Assert.Equal(("shooter", Json, "; asm\n"), (back.Sprites["thing"].Kind, back.Sprites["thing"].Config, back.Sprites["thing"].Source));
        Assert.Equal([0, 0xFF], back.Sprites["thing"].Files["t.bin"]);
        Assert.Equal("thing", back.SpriteSlots["105:B0"]);
        Assert.Equal("; r\n", back.PixiFiles["routines/GetDrawInfo.asm"]);
        Assert.Empty(ProjectFile.FromJson("{}").Sprites);                            // an older .pdp
    }

    [RealRomFact]
    public void the_library_and_slots_through_the_session()
    {
        string dir = Directory.CreateTempSubdirectory("pipedream-proj-").FullName;
        var s = new Services.EditorSession();
        Assert.True(s.NewProject(Path.Combine(dir, "proj"), ReferenceRoms.Vanilla), s.Status);
        Assert.Empty(s.CustomSprites);

        Assert.Equal("added Hopper", s.NewCustomSprite("Hopper", "sprite", out var made));
        Assert.Equal("Hopper", made);
        Assert.Equal("Hopper is already in the project", s.NewCustomSprite("Hopper", "sprite", out _));
        Assert.Contains("print \"MAIN \",pc", s.CustomSpriteSource("Hopper"));
        Assert.Equal("Hopper in slot 1A", s.SetSpriteSlot("1a", "Hopper"));
        Assert.Equal("slot C0 holds a shooter, and Hopper is a sprite", s.SetSpriteSlot("C0", "Hopper"));
        Assert.Equal("\"E0\" is not a sprite slot (00-DF, level:B0-BF, or a type and its slot: cluster 01, smoke 00…)", s.SetSpriteSlot("E0", "Hopper"));
        var row = s.CustomSprites[0];
        Assert.Equal(("Hopper", "sprite", 0x36, "Hopper"), (row.Name, row.Kind, row.ActLike, row.Description));
        Assert.Equal(["1A"], row.Slots);

        Assert.Contains("config not saved", s.SetCustomSpriteConfig("Hopper", "{"));
        var c = PixiConfig.Parse(s.CustomSpriteConfig("Hopper")!);
        c.ActLike = 0x0F;
        Assert.Equal("Hopper config saved", s.SetCustomSpriteConfig("Hopper", c.ToJson()));
        Assert.Equal(0x0F, s.CustomSprites[0].ActLike);

        Assert.StartsWith("imported 6 sprite(s) into 7 slot(s), 6 shared file(s); ", s.ImportPixiFolder(PixiFolder()));
        Assert.Equal(7, s.CustomSprites.Count);                              // Hopper and the folder's six
        Assert.Equal("Choose a PIXI folder or use Import for individual sprites.", s.ImportPixiFolder(dir));

        Assert.Equal("deleted thing", s.DeleteCustomSprite("thing"));
        Assert.DoesNotContain(s.CustomSprites, r => r.Slots.Contains("00"));        // its slots went with it
        Assert.Equal("slot 1A emptied", s.SetSpriteSlot("1A", null));
    }

    [RealRomFact]
    public void a_sprites_slots_are_set_as_a_list()
    {
        string dir = Directory.CreateTempSubdirectory("pipedream-proj-").FullName;
        var s = new Services.EditorSession();
        Assert.True(s.NewProject(Path.Combine(dir, "proj"), ReferenceRoms.Vanilla), s.Status);
        s.NewCustomSprite("Hopper", "sprite", out _);
        s.NewCustomSprite("Gun", "shooter", out _);

        Assert.Equal("Hopper in slot(s) 105:B0, 1A", s.SetCustomSpriteSlots("Hopper", "1a, 105:b0"));
        Assert.Equal(["105:B0", "1A"], s.CustomSprites.Single(r => r.Name == "Hopper").Slots);
        Assert.Equal("Hopper in slot(s) 1B", s.SetCustomSpriteSlots("Hopper", "1B"));     // the others are let go
        Assert.Equal(["1B"], s.CustomSprites.Single(r => r.Name == "Hopper").Slots);
        Assert.Equal("slot C0 holds a shooter, and Hopper is a sprite", s.SetCustomSpriteSlots("Hopper", "1B C0"));
        Assert.Equal(["1B"], s.CustomSprites.Single(r => r.Name == "Hopper").Slots);       // refused whole
        Assert.Equal("Gun in slot(s) C0", s.SetCustomSpriteSlots("Gun", "C0"));
        Assert.Equal("Hopper is in no slot", s.SetCustomSpriteSlots("Hopper", ""));
        s.NewCustomSprite("Bird", PixiImport.Overworld, out _);
        Assert.Equal("Bird in slot(s) overworld 05, overworld 06", s.SetCustomSpriteSlots("Bird", "overworld 05, Overworld 6"));   // a kind's slot is two words
    }

    /// <summary>The Custom sprites window lists the library with kinds and slots, and the
    /// buttons that act on one sprite wait for a selection.</summary>
    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void the_custom_sprites_window_lists_the_library()
    {
        if (!File.Exists(ReferenceRoms.Vanilla)) return;
        string dir = Directory.CreateTempSubdirectory("pipedream-proj-").FullName;
        var s = new Services.EditorSession();
        Assert.True(s.NewProject(Path.Combine(dir, "proj"), ReferenceRoms.Vanilla), s.Status);
        s.ImportPixiFolder(PixiFolder());

        var w = new Ui.CustomSpritesWindow(s);
        w.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var list = w.GetControl<ListBox>("List");
        var rows = ((System.Collections.IEnumerable)list.ItemsSource!).Cast<Ui.CustomSpritesWindow.Row>().ToList();
        Assert.Equal([new("bullets", "shooter", "C0", "bullets (extra bit clear)"),
                      new("hammer", "extended", "03", ""),
                      new("puff", "smoke", "00", ""),
                      new("sparkle", "cluster", "00", ""),
                      new("thing", "sprite", "00, 01", "Thing"),
                      new("walker", "sprite", "Level 105 · B0", "walker (extra bit clear)")], rows);
        Assert.False(w.GetControl<Button>("SlotsButton").IsEnabled);
        list.SelectedIndex = 1;
        Assert.True(w.GetControl<Button>("SlotsButton").IsEnabled);
        Assert.False(w.GetControl<Button>("ConfigButton").IsEnabled);         // an extended sprite has no config
        list.SelectedIndex = 4;
        Assert.True(w.GetControl<Button>("ConfigButton").IsEnabled);
        w.Close();
    }

    /// <summary>The Sprites catalog offers each slotted custom sprite under its Lunar Magic list
    /// names, with the custom extra bits (3 for an extra-bit entry) and the entry's extra bytes,
    /// and placing one keeps them. A level's own B0 shows only in that level.</summary>
    [Fact]
    public void the_sprite_catalog_offers_custom_sprites_by_their_list_names()
    {
        if (!File.Exists(ReferenceRoms.Vanilla)) return;
        string dir = Directory.CreateTempSubdirectory("pipedream-proj-").FullName;
        var s = new Services.EditorSession();
        Assert.True(s.NewProject(Path.Combine(dir, "proj"), ReferenceRoms.Vanilla), s.Status);
        var c = PixiConfig.Parse(Json);                                   // two extra bytes clear, four set
        c.Collection.Add(new PixiConfig.CollectionEntry { Name = "Thing, fast", ExtraBit = true, Bytes = [1, 2, 3, 4, 5, 0, 0, 0, 0, 0, 0, 0] });
        s.NewCustomSprite("thing", "sprite", out _);
        s.SetCustomSpriteConfig("thing", c.ToJson());
        s.SetCustomSpriteSlots("thing", "1A");
        s.NewCustomSprite("local", "sprite", out _);
        s.SetCustomSpriteSlots("local", "106:B0, 7B");                      // 7B: placed, it is the goal tape
        s.ShowLevel(0x105);

        var custom = s.SpriteCatalog().Items.Where(i => i.Extra >= 2).ToList();
        Assert.Equal(["1A  Thing  · custom", "1A  Thing, fast  · custom"], custom.Select(i => i.Label));
        Assert.Equal(2, custom[0].Extra);
        Assert.Equal([7, 9], custom[0].ExtraBytes);
        Assert.Equal(3, custom[1].Extra);
        Assert.Equal([1, 2, 3, 4], custom[1].ExtraBytes);
        Assert.Contains(s.SpriteCatalog().Items, i => i.Number == 0x1A && i.Extra == 0);   // SMW's 1A is still there
        Assert.Equal(0, s.SpriteCatalog().Items.Single(i => i.Number == 0x7B).Extra);

        Assert.True(s.Sprites!.Place(0x1A, 20, 10, custom[1].Extra, custom[1].ExtraBytes));
        var placed = s.Sprites.Sprites.Sprites[^1];
        Assert.Equal((0x1A, 3), (placed.Number, placed.Extra));
        Assert.Equal([1, 2, 3, 4], placed.ExtraBytes);

        s.ShowLevel(0x106);
        Assert.Contains(s.SpriteCatalog().Items, i => i.Number == 0xB0 && i.Extra == 2);
    }
}