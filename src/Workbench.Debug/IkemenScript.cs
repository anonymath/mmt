using System.Text;
using static Workbench.Debug.WinMugenLayout;

namespace Workbench.Debug;

/// <summary>IKEMENの中で毎コマ動くLua。値を1コマ分送り、返事を待つ。送る値の並びは、読む側と同じ表から作る。</summary>
internal static class IkemenScript
{
    public const string PipeVariable = "MMT_IKEMEN_PIPE", FileName = "mmt_link.lua", Mark = "M.U.G.E.N Master-Tool";

    /// <param name="Name">変数の一覧に出す名前。</param>
    /// <param name="Lua">値を返す式。</param>
    /// <param name="At">WinMUGENの並びでも読む値の、実体の中の位置。負なら小数。0なら一覧に出すだけ。</param>
    public sealed record Item(string Name, string Lua, int At = 0);

    public static readonly Item[] Items =
    [
        new("id", "id()", Entity.PlayerId), new("name", "name()"), new("ishelper", "isHelper()", Entity.IsHelper), new("teamside", "teamSide()", Entity.Side),
        new("alive", "alive()", Entity.Alive), new("life", "life()", Entity.Life), new("lifemax", "lifeMax()", Entity.LifeMax), new("power", "power()", Entity.Power), new("powermax", "powerMax()"), new("ctrl", "ctrl()", Entity.Ctrl),
        new("redlife", "redLife()"), new("dizzypoints", "dizzyPoints()"), new("guardpoints", "guardPoints()"),
        // このLuaは時計が進んだ後に動く。本体のデバッグ表示と同じに1を引くと、そのコマの値になる。
        new("stateno", "stateNo()", Entity.StateNo), new("prevstateno", "prevStateNo()", Entity.PrevStateNo), new("time", "time() - 1", Entity.Time),
        new("statetype", "stateType()"), new("movetype", "moveType()"), new("physics", "physics()"),
        new("anim", "anim()"), new("animtime", "animTime()"), new("animelemno(0)", "animElemNo(0)"),
        new("pos x", "posX()"), new("pos y", "posY()", -Entity.PosY), new("pos z", "posZ()"), new("vel x", "velX()"), new("vel y", "velY()", -Entity.VelY), new("vel z", "velZ()"),
        new("screenpos x", "screenPosX()"), new("screenpos y", "screenPosY()"), new("facing", "facing()", Entity.Facing), new("attack", "attack()"), new("attackmul", "attackMul()", -Entity.AttackMul), new("defence", "defence()"),
        new("scale x", "scaleX()"), new("scale y", "scaleY()"), new("angle", "angle()"), new("sprpriority", "sprPriority()"), new("layerno", "layerNo()"),
        new("frontedgedist", "frontEdgeDist()"), new("frontedgebodydist", "frontEdgeBodyDist()"), new("backedgedist", "backEdgeDist()"), new("backedgebodydist", "backEdgeBodyDist()"),
        new("p2life", "p2Life()"), new("p2stateno", "p2StateNo()"), new("p2statetype", "p2StateType()"), new("p2movetype", "p2MoveType()"),
        new("p2dist x", "p2DistX()"), new("p2dist y", "p2DistY()"), new("p2dist z", "p2DistZ()"), new("p2bodydist x", "p2BodyDistX()"), new("p2bodydist y", "p2BodyDistY()"), new("p2bodydist z", "p2BodyDistZ()"),
        new("parentdist x", "parentExist() and parentDistX()"), new("parentdist y", "parentExist() and parentDistY()"), new("rootdist x", "isHelper() and rootDistX()"), new("rootdist y", "isHelper() and rootDistY()"),
        new("movecontact", "moveContact()"), new("movehit", "moveHit()"), new("moveguarded", "moveGuarded()"), new("movereversed", "moveReversed()"), new("movecountered", "moveCountered()"),
        new("hitcount", "hitCount()", Entity.HitCount), new("uniqhitcount", "uniqHitCount()", Entity.UniqHitCount), new("hitdefattr", "hitDefAttr()"), new("combocount", "comboCount()"), new("firstattack", "firstAttack()"),
        new("receiveddamage", "receivedDamage()"), new("receivedhits", "receivedHits()"), new("inguarddist", "inGuardDist()"),
        new("hitpausetime", "hitPauseTime()", Entity.HitPauseTime), new("hitshakeover", "hitShakeOver()"), new("hitover", "hitOver()"), new("hitfall", "hitFall()"), new("canrecover", "canRecover()"),
        new("hitvel x", "hitVelX()"), new("hitvel y", "hitVelY()"), new("hitoverridden", "hitOverridden()"), new("pausetime", "pauseTime()"), new("airjumpcount", "airJumpCount()"),
        new("numhelper", "numHelper()"), new("numexplod", "numExplod()"), new("numproj", "numProj()"), new("numtarget", "numTarget()"), new("numenemy", "numEnemy()"), new("numpartner", "numPartner()"),
        new("helperindex", "helperIndex()"), new("playerno", "playerNo()"), new("authorname", "authorName()"), new("ailevel", "aiLevel()"), new("standby", "standby()"),
        new("palno", "palNo()"), new("teammode", "teamMode()"), new("ishometeam", "isHomeTeam()"),
        new("roundno", "roundNo()"), new("roundstate", "roundState()"), new("roundsexisted", "roundsExisted()"), new("matchno", "matchNo()"), new("matchover", "matchOver()"),
        new("win", "win()"), new("winko", "winKO()"), new("wintime", "winTime()"), new("winperfect", "winPerfect()"), new("lose", "lose()"), new("loseko", "loseKO()"), new("losetime", "loseTime()"), new("drawgame", "drawGame()"),
        new("gametime", "gameTime()"), new("fighttime", "fightTime()"), new("tickspersecond", "ticksPerSecond()"),
    ];

    /// <summary>一覧には名前を出さず、ほかの値を組み立てるのに使うもの。</summary>
    public static readonly string[] Extras = ["owner", "parent", "root", "p2", "helperid", "attacker", "targets", "character", "commands", "projectiles", "explods", "flags", "maps"];

    private static string Quoted(IEnumerable<string> names) => string.Join(", ", names.Select(n => $"'{n}'"));

    public static string Text()
    {
        var s = new StringBuilder("-- M.U.G.E.N Master-Tool が置く、値を受け取るためのファイル。ツールから起動した時だけ働く。消してもよい。\n");
        s.Append("local pipe = os.getenv('").Append(PipeVariable).Append("') and io.open(os.getenv('").Append(PipeVariable).Append("'), 'r+')\nif not pipe then return end\n");
        s.Append("local items = {\n").AppendJoin("", Items.Select(i => $"\tfunction() return {i.Lua} end,\n")).Append("}\n");
        s.Append("local hitvars = {").Append(Quoted(EntityValue.HitVarNames)).Append("}\n");
        s.Append("local consts = {").Append(Quoted(EntityValue.ConstNames)).Append("}\n");
        s.Append("local asserts = {").Append(Quoted([.. Entity.FlagNames, .. Game.FlagNames.Select(n => n == "noko" ? "globalnoko" : n ?? "")])).Append("}\n");
        s.Append("local mark = '").Append(Mark).Append("'\n");
        return s.Append(Body).ToString();
    }

    private const string Body = """
        -- いない相手を呼ぶと、IKEMENのデバッグ表示に警告が出て、キャラの警告が埋もれる。先に、いるかを確かめる。
        local known, names, maps, bad, hurting, stepping, checked = {}, {}, {}, {}, {}, false, false

        local chained, nested, order = false, false, nil

        local function text(v)
        	local kind = type(v)
        	if kind == 'number' then return v elseif kind == 'string' then return v:find('%c') and (v:gsub('%c', ' ')) or v end
        	return v and 1 or 0
        end

        -- その版にない値は '-' にして、次からは呼ばない。
        local function get(key, ...)
        	if bad[key] then return '-' end
        	local ok, v = pcall(...)
        	if ok then return text(v) end
        	bad[key] = true
        	return '-'
        end

        local function other(n, go, ...)
        	local found = go(...) and id() or -1
        	playerIndex(n)
        	return found
        end

        local function entity(n, careful)
        	local t = {}
        	if careful then
        		for i = 1, #items do t[i] = get(items[i], items[i]) end
        	else
        		for i = 1, #items do local f = items[i]; t[i] = bad[f] and '-' or text(f()) end
        	end
        	local me = id()
        	t[#t + 1] = text(getStateOwnerId())
        	t[#t + 1] = text(parentExist() and other(n, parent) or -1)
        	t[#t + 1] = text(isHelper() and other(n, root) or -1)
        	t[#t + 1] = text(other(n, p2))
        	t[#t + 1] = isHelper() and text(helperVar('id')) or '0'
        	t[#t + 1] = text(getHitVar('playerid'))
        	local found = {}
        	for i = 0, math.min(numTarget(), 8) - 1 do found[#found + 1] = other(n, target, -1, i) end
        	t[#t + 1] = table.concat(found, ' ')
        	local number = playerNo()
        	t[#t + 1] = getSelectNo() >= 0 and getCharFileName(getSelectNo()) or ''
        	found = {}
        	for i, name in ipairs(names[number] or {}) do found[i] = command(name) and '1' or '0' end
        	t[#t + 1] = table.concat(found)
        	found = {}
        	for i = 0, math.min(numProj(), 32) - 1 do
        		found[#found + 1] = table.concat({projVar(-1, i, 'projid') or 0, projVar(-1, i, 'anim') or 0, projVar(-1, i, 'pos x') or 0, projVar(-1, i, 'pos y') or 0, projVar(-1, i, 'facing') or 1}, ' ')
        	end
        	t[#t + 1] = table.concat(found, ';')
        	found = {}
        	for i = 0, math.min(numExplod(), 32) - 1 do
        		found[#found + 1] = table.concat({explodVar(-1, i, 'id') or 0, explodVar(-1, i, 'anim') or 0, explodVar(-1, i, 'pos x') or 0, explodVar(-1, i, 'pos y') or 0, explodVar(-1, i, 'time') or 0, explodVar(-1, i, 'removetime') or 0}, ' ')
        	end
        	t[#t + 1] = table.concat(found, ';')
        	found = {}
        	for i, name in ipairs(asserts) do found[i] = name ~= '' and isAsserted(name) and '1' or '0' end
        	t[#t + 1] = table.concat(found)
        	found = {}
        	for i, name in ipairs(maps[number] or {}) do found[i] = name .. '\31' .. text(map(name)) end
        	t[#t + 1] = table.concat(found, '\31')
        	-- 食らっていない間は変わらないので、前と同じという印だけを送る。
        	local hurt = moveType() == 'H'
        	if hurt or hurting[me] ~= false then
        		for i = 1, #hitvars do t[#t + 1] = get(hitvars[i], getHitVar, hitvars[i]) end
        	else t[#t + 1] = '=' end
        	hurting[me] = hurt
        	for i = 0, 59 do t[#t + 1] = text(var(i)) end
        	for i = 0, 39 do t[#t + 1] = text(fvar(i)) end
        	for i = 0, 4 do t[#t + 1] = text(sysVar(i)) end
        	for i = 0, 4 do t[#t + 1] = text(sysFvar(i)) end
        	-- 定数は変わらないので、はじめて見た時だけ送る。
        	if not known[me] then
        		known[me] = true
        		for i = 1, #consts do t[#t + 1] = get(consts[i], const, consts[i]) end
        	end
        	return table.concat(t, '\t')
        end

        local fields = {}
        local function split(line)
        	fields = {}
        	for part in (line .. '\t'):gmatch('(.-)\t') do fields[#fields + 1] = part end
        end

        -- 1行の返事を、ok が来るまで順に行う。
        local function obey()
        	while true do
        		local line = pipe:read('*l')
        		if not line then error('closed') end
        		split((line:gsub('\r', '')))
        		local what, value = fields[1], tonumber(fields[2])
        		if what == 'ok' then return
        		elseif what == 'pause' then togglePause(true)
        		elseif what == 'run' then togglePause(false)
        		elseif what == 'step' then stepping = true; togglePause(false)
        		elseif what == 'time' then setTime(value)
        		elseif what == 'speed' then setAccel(value)
        		elseif what == 'boxes' then toggleClsnDisplay(value == 1)
        		elseif what == 'text' then if (value == 1) ~= debugMode('debugdisplay') then toggleDebugDisplay(true) end
        		elseif what == 'names' or what == 'maps' then
        			local list = {}
        			for i = 3, #fields do list[#list + 1] = fields[i] end
        			if what == 'maps' then maps[value] = list else names[value] = list end
        		elseif what == 'chain' then chained = true
        		elseif what == 'next' then
        			order = {}
        			for i = 2, #fields do
        				if fields[i]:sub(1, 1) == '-' then order[fields[i]] = (fields[i + 1] or '-'):sub(1, 1) == '-' and '' or fields[i + 1] end
        			end
        		end
        	end
        end

        local function send(lines)
        	if not pipe then return end
        	local ok, e = pcall(function()
        		lines[#lines + 1] = 'E\n'
        		pipe:write(table.concat(lines, '\n'))
        		if pipe.flush then pipe:flush() end
        		obey()
        	end)
        	if ok then return end
        	pcall(function() pipe:close() end)
        	pipe = nil
        	pcall(togglePause, false)
        end

        clearConsole()
        printConsole(mark)
        send({'C'})
        clearConsole()

        hook.add('loop', 'mmt', function()
        	if not pipe then return end
        	-- frameStep は、この呼び出しのすぐ後に消されて効かない。1コマ動かして、ここで止める。
        	if stepping then stepping = false; togglePause(true) end
        	local lines = {table.concat({'F', gameTime(), text(paused()), roundState(), roundNo(), timeRemaining(), matchNo(), getWinnerTeam()}, '\t')}
        	local careful = not checked
        	local function all()
        		local n = 0
        		while n < 60 and playerIndexExist(n) and playerIndex(n) do lines[n + 2] = entity(n, careful); n = n + 1 end
        	end
        	-- 途中で失敗したら、1つずつ確かめながら取り直す。
        	if not pcall(all) then careful, known, hurting, lines = true, {}, {}, {lines[1]}; pcall(all) end
        	checked = true
        	player(1)
        	send(lines)
        end)

        -- 試合の外の画面は、どれも refresh で1枚ずつ窓に出る。
        local show = refresh
        refresh = function(...)
        	show(...)
        	if pipe then known, hurting = {}, {}; send({'S'}) end
        end

        -- 引数で始めた対戦は、最後に os.exit を呼んで終わる。そこで次の引数を待ち、同じ処理をもう一度通す。
        local exit = os.exit
        os.exit = function(...)
        	if nested then return end
        	nested = chained
        	while chained and pipe do
        		known, hurting, order = {}, {}, nil
        		while pipe and not order do show(); send({'W'}) end
        		if order then
        			local flags = order
        			getCommandLineFlags = function() return flags end
        			main.f_commandLine()
        		end
        	end
        	exit(...)
        end
        """;
}
