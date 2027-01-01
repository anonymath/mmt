using Workbench.Formats;

/// <summary>エンジンごとの辞書と点検を、小さなキャラで確かめる。</summary>
internal static class EngineProbe
{
    private const string States = """
        [Statedef 0]
        type = S
        [State 0, a]
        type = RemapPal
        trigger1 = AILevel > 0
        source = 1, 1
        dest = 1, 2
        [State 0, b]
        type = MapSet
        trigger1 = name = "ScreenWidth" && Const(size.xscale) > 0
        map = "x"
        value = 1
        [State 0, c]
        type = Zoom
        trigger1 = ScreenWidth > 0
        scale = 2
        [State 0, d]
        type = PlaySnd
        trigger1 = GetHitVar(redlife) = 0
        value = 0, 0
        volume = 0
        volumescale = 100
        [State 0, e]
        type = AssertSpecial
        trigger1 = Cond(1, 1, 0)
        flag = NoWalk
        flag2 = NoInput
        [State 0, f]
        type = TagIn
        trigger1 = 1
        stateno = 1
        [State 0, g]
        type = Nonsense
        trigger1 = AnimElemTime(0) = 0
        [State 0, h]
        type = LifeAdd
        trigger1 = 1
        [State 0, i]
        type = DisplayToClipboard
        trigger1 = 1
        text = "%n"
        params = 1
        """;

    public static int Run()
    {
        var folder = Directory.CreateTempSubdirectory("mmt_engines").FullName;
        var bad = 0;
        void Expect(string what, string found, string wanted)
        {
            if (found == wanted) return;
            bad++;
            Console.WriteLine($"BAD {what}\n  found  {found}\n  wanted {wanted}");
        }
        try
        {
            File.WriteAllText(Path.Combine(folder, "a.cns"), States);
            foreach (var n in new[] { "a.cmd", "a.air", "a.zss" }) File.WriteAllText(Path.Combine(folder, n), "");
            File.WriteAllBytes(Path.Combine(folder, "a.sff"), [.. "ElecbyteSpr\0"u8, 0, 0, 0, 2]);
            string Found(EngineKind engine, string version)
            {
                var def = Path.Combine(folder, "a.def");
                File.WriteAllText(def, $"[Info]\nname = \"a\"\nmugenversion = {version}\n[Files]\ncmd = a.cmd\ncns = a.cns\nst = a.cns\nst1 = a.zss\nsprite = a.sff\nanim = a.air\n");
                return string.Join(' ', CharacterCheck.Run(new CharacterFiles(def, folder), TimeSpan.FromSeconds(6), engine).Where(f => !f.Rule.StartsWith("def") && !f.Rule.StartsWith("file"))
                    .Select(f => $"{f.Rule}:{(f.Rule == "other.key" ? f.Values[1] : f.Values.FirstOrDefault())}{(f.CanCrash ? "!" : "")}"));
            }
            Expect("WinMUGEN", Found(EngineKind.WinMugen, "04,14,2002"), "sff.new:a.sff zss:a.zss other:RemapPal other:AILevel other:MapSet other:Zoom other:ScreenWidth other.key:volumescale other:GetHitVar(redlife) other:NoInput other:Cond type.unknown:Nonsense elem:! need:LifeAdd! mem:!");
            Expect("1.1 old", Found(EngineKind.Mugen11, "04,14,2002"), "zss:a.zss version:AILevel! other:MapSet version:Zoom! version:ScreenWidth! other.key:volume other:GetHitVar(redlife) other:NoInput other:TagIn type.unknown:Nonsense need:LifeAdd! fmt.bad:%n!");
            Expect("1.1 1.0", Found(EngineKind.Mugen11, "1.0"), "zss:a.zss other:MapSet version:Zoom! version:ScreenWidth! other.key:volume other:GetHitVar(redlife) other:NoInput other:TagIn type.unknown:Nonsense need:LifeAdd! fmt.bad:%n!");
            Expect("1.1 1.1", Found(EngineKind.Mugen11, "1.1"), "zss:a.zss other:MapSet other.key:volume other:GetHitVar(redlife) other:NoInput other:TagIn type.unknown:Nonsense need:LifeAdd! fmt.bad:%n!");
            string Script(string body)
            {
                var script = new ScriptFile(CharacterFiles.Split(body));
                return string.Join(' ', script.Problems.Select(p => $"{p.Line}:{p.Rule}:{string.Join(',', p.Values)}"));
            }
            const string Good = """
                # 注釈 {
                [Function add(a, b) sum]
                let sum = $a + $b; # 終わり
                [StateDef -2]
                ignoreHitPause if time = 0 && name != "a;b#{" {
                    helper{id: 1; stateNo: 3;
                        pos: 1, 2}
                    helper(1), var(3) := 4;
                    let x, _ = call add(1, 2);
                } else if $x > 0 { let y = 1; } else { var(1) := $y; }
                for i = 0; $i < 3; 1 { if $i = 2 { break; } else { continue; } }
                while time { switch time { case 1; 2: null{} default: call add(1, 2); } }
                [StateDef 200; type: S;
                    anim: 200;]
                persistent(2) if 1 { velSet{x: 1;} }
                let z
                 = 1;
                x{}
                """;
            Expect("zss good", Script(Good), "");
            Expect("zss blocks", string.Join(' ', new ScriptFile(CharacterFiles.Split(Good)).Blocks.Where(b => b.IsStatedef || b.Value("type") is not null).Select(b => $"{b.State}:{b.Value("type")}:{b.Line}-{b.LastLine}")), "-2::4-4 -2:helper:6-7 -2:null:12-12 200:S:13-14 200:velSet:15-15 200:x:18-18");
            var converted = ScriptFile.FromCns("; 説明\n[Statedef 200, 技]\ntype = S ; 立ち\nanim = 200\n\n[State 200, a]\ntype = HitDef\ntriggerall = Time = 1\ntrigger1 = A || B\ntrigger1 = C\ntrigger2 = D\npersistent = 0\nignorehitpause = 1\ndamage = 1, 2\nid = 3\n");
            Expect("cns to zss", converted, "# 説明\n# 立ち\n[StateDef 200; type: S; anim: 200;] # 技\nignoreHitPause persistent(0) if Time = 1 && (((A || B) && C) || (D)) {\n\tHitDef{damage: 1, 2; id: 3}\n}\n");
            Expect("cns to zss reads", Script(converted), "");
            foreach (var (body, wanted) in new[]
            {
                ("[StateDef 1]\nvelSet{x: 1 y: 2}\n[StateDef 2]\nvelSet{x: 1; x: 2}", "2:zss.token:;,: 4:zss.twice:x"), ("[StateDef 1; type: S]\n", "1:zss.token:;,]"), ("[StateDef 1]\nif 1 {\n[StateDef 2]\n", "3:zss.token:},["),
                ("[StateDef 1]\n[StateDef 1]", "2:zss.state:1"), ("[StateDef -1; type: S;]\npersistent(1) { }", "1:zss.negative:-1 2:zss.persistent:"), ("[StateDef 1]\nvar(1) = 2;\nbreak;\n$q := 1;", "2:zss.unused:var(1) = 2 3:zss.loop:break 4:zss.unused:$q := 1 4:zss.local:$q"),
                ("[StateDef 1]\nnull{} null{}", "2:zss.token:\u21B5,null"), ("[StateDef 1]\nif name = \"a {\n}", "2:zss.token:\",-"), ("[Function f()]\n[Function f()]", "2:zss.function:f"), ("[State 1]\n", "1:zss.token:StateDef / Function,state"), ("[StateDef 1]\n}", "2:zss.token:[,}"), ("[StateDef 1]\nvar(1) := 1", "2:zss.token:;,-"),
            }) Expect(body, Script(body), wanted);
            Expect("IKEMEN", Found(EngineKind.Ikemen, "1.1"), "type.unknown:Nonsense need:LifeAdd");
        }
        finally { Directory.Delete(folder, true); }
        foreach (var k in Enum.GetValues<EngineKind>())
        {
            var w = Words.For(k);
            Console.WriteLine($"{k}: controllers {w.Controllers.Count} triggers {w.Triggers.Count} flags {w.Values["flag"].Length} bad {bad}");
            foreach (var c in w.Controllers.Values.Where(c => c.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != c.Keys.Count())) { bad++; Console.WriteLine($"BAD twice {c.Name}: {string.Join(',', c.Keys.GroupBy(x => x.ToLowerInvariant()).Where(g => g.Count() > 1).Select(g => g.Key))}"); }
            foreach (var m in w.Musts.Where(m => !w.Controllers.TryGetValue(m.Key, out var c) || m.Value.SelectMany(v => v.Split('/')).Any(v => !c.Keys.Contains(v)))) { bad++; Console.WriteLine($"BAD must {m.Key}"); }
        }
        return bad == 0 ? 0 : 1;
    }
}
