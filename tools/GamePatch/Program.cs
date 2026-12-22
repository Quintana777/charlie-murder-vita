using System.Collections.Generic;
// Charlie Murder Vita rebuild: GamePatch <in CharlieMurder.exe> <out CharlieMurder.exe>
// Empties game methods that the Vita build does not need (Steam/Xbox Live features with no service behind them),
// so they return at once. Each entry is a void method of the game; the list is printed on every build.
// Works on the user's local copy only; the result stays in out/ and is never published.
using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

static class GamePatch
{
	// type, method, why
	static readonly (string type, string method, string why)[] Empty =
	{
		// Steam leaderboards: a thread per write, a fake network session spun up in a busy loop, a KeyNotFound
		// exception, and locks shared with the main thread's Steam update; the main thread stalled 28-61 ms at
		// every write in session 14. Writes only: the leaderboard menu can still be opened (empty).
		("CharlieWin.leaderboards.LeaderBoard", "Write", "Steam leaderboard writes"),
		// Steam/Live rich presence ("Questing (Local): <area>"), set on menu/level/idle changes
		("CharlieXBLA.xdktools.PresenceMgr", "SetMode", "rich presence"),
		("CharlieXBLA.xdktools.PresenceMgr", "SetIdle", "rich presence"),
		("CharlieXBLA.xdktools.PresenceMgr", "Resume", "rich presence"),
	};

	static int Main(string[] args)
	{
		if (args.Length == 3 && args[0] == "--refs") return Refs(args[1], args[2], null);
		if (args.Length == 4 && args[0] == "--verify") return Refs(args[1], args[2], args[3]);
		if (args.Length != 2) { Console.Error.WriteLine("usage: GamePatch <in exe> <out exe>"); return 2; }
		var resolver = new DefaultAssemblyResolver();
		resolver.AddSearchDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(args[0])));
		using var module = ModuleDefinition.ReadModule(args[0], new ReaderParameters { AssemblyResolver = resolver, InMemory = true });
		foreach (var ty in module.GetTypes()) foreach (var mm in ty.Methods) if (mm.HasBody) LongBranches(mm.Body);
		int done = 0;
		foreach (var (typeName, methodName, why) in Empty)
		{
			var type = module.GetType(typeName);
			if (type == null) { Console.Error.WriteLine($"GamePatch: type {typeName} not found"); return 1; }
			var methods = type.Methods.Where(m => m.Name == methodName && m.HasBody).ToList();
			if (methods.Count == 0) { Console.Error.WriteLine($"GamePatch: {typeName}.{methodName} not found"); return 1; }
			foreach (var m in methods)
			{
				if (m.ReturnType.MetadataType != MetadataType.Void) { Console.Error.WriteLine($"GamePatch: {m.FullName} is not void"); return 1; }
				var body = m.Body;
				body.Instructions.Clear();
				body.ExceptionHandlers.Clear();
				body.Variables.Clear();
				body.InitLocals = false;
				body.GetILProcessor().Emit(OpCodes.Ret);
				Console.WriteLine($"   emptied {m.FullName} ({why})");
				done++;
			}
		}
		done += VitaPortChanges(module);
		done += NoBloomSwitch(module);
		done += BloomMergeSwitch(module);
		done += SettingsMenuPatch(module);
		done += SafeSavePatch(module);
		done += PauseOnResumePatch(module);
		done += PhoneCachePatch(module);
		done += AchievementsPatch(module);
		done += PostScreenPatch(module);
		done += OnlineOffPatch(module);
		// the timing calls only go in for a measuring build (set CM_CALLPROF_PATCH=1 before build.ps1): the final build
		// (2026-12-18) leaves Game1's main loop as the game shipped it
		if (Environment.GetEnvironmentVariable("CM_CALLPROF_PATCH") == "1") done += CallProfPatch(module);
		// every patch may insert code, so all branches stay in their long form (valid IL; the AOT compiler does not mind)
		module.Write(args[1]);
		Console.WriteLine($"   GamePatch: {done} methods emptied -> {args[1]}");
		return 0;
	}

	// The Vita changes to the game itself, on the Steam CharlieMurder.exe (2026-12-22: the kit starts from the player's
	// own Steam copy). The same three changes the first community Vita port made, done here as patches:
	//   1. Settings: the vibration row (no rumble on the Vita) chooses where the triggers are: "TRIGGERS: FRONT TOUCH"
	//      / "TRIGGERS: BACK TOUCH"; after every store to flibitPort.CurrentVibration (menu, defaults, config.ini):
	//      GamePad.SetTriggerTouchRearEXT(flibitPort.CurrentVibration != 0)   (FNA's touch triggers, see GamePad.cs)
	//   2. BloomComponent.CreateTargs: the bloom targets at a quarter of the screen instead of a half
	//   3. flibitPort: a pad that is not a keyboard is a DualShock4 (PlayStation button icons), not an Xbox 360 pad
	// Skipped when the exe already has them.
	static int VitaPortChanges(ModuleDefinition module)
	{
		var settings = module.GetType("CharlieWin.menu.levels.Settings") ?? throw new Exception("Settings not found");
		var flibit = module.Types.Single(t => t.Name == "flibitPort");
		var bloom = module.GetType("Yuki_Win.gameRender.bloom.BloomComponent") ?? throw new Exception("BloomComponent not found");
		bool Has(TypeDefinition t, string s) => t.Methods.Any(m => m.HasBody && m.Body.Instructions.Any(i => i.OpCode == OpCodes.Ldstr && (string) i.Operand == s));
		if (Has(settings, "TRIGGERS: FRONT TOUCH") || Has(settings, "TRIGGERS"))
		{
			Console.WriteLine("   Vita port changes: already in this exe");
			return 0;
		}
		IMetadataScope fna = module.GetTypeReferences().First(r => r.Namespace == "Microsoft.Xna.Framework.Graphics" && r.Name == "Texture2D").Scope;
		var setRear = new MethodReference("SetTriggerTouchRearEXT", module.TypeSystem.Void, new TypeReference("Microsoft.Xna.Framework.Input", "GamePad", module, fna));
		setRear.Parameters.Add(new ParameterDefinition(module.TypeSystem.Boolean));
		var vib = flibit.Fields.Single(f => f.Name == "CurrentVibration");

		// 1a. the two labels: CharlieText.pc_vibration + ": ON" / ": OFF"
		int labels = 0;
		foreach (var m in settings.Methods.Where(m => m.HasBody))
		{
			var ins = m.Body.Instructions;
			for (int i = 0; i + 2 < ins.Count; i++)
				if (ins[i].OpCode == OpCodes.Call && ins[i].Operand is MethodReference g && g.Name == "get_pc_vibration" &&
				    ins[i + 1].OpCode == OpCodes.Ldstr && ins[i + 2].OpCode == OpCodes.Call && ((MethodReference) ins[i + 2].Operand).Name == "Concat")
				{
					string s = (string) ins[i + 1].Operand;
					ins[i].OpCode = OpCodes.Ldstr; ins[i].Operand = s == ": ON" ? "TRIGGERS: FRONT TOUCH" : "TRIGGERS: BACK TOUCH";
					ins[i + 1].OpCode = OpCodes.Nop; ins[i + 1].Operand = null;
					ins[i + 2].OpCode = OpCodes.Nop; ins[i + 2].Operand = null;
					labels++;
				}
		}
		if (labels != 2) throw new Exception("Settings: vibration labels " + labels);

		// 1b. the touch side follows every store to CurrentVibration
		int stores = 0;
		foreach (var m in settings.Methods.Concat(flibit.Methods).Where(m => m.HasBody).ToList())
		{
			var il = m.Body.GetILProcessor();
			foreach (var st in m.Body.Instructions.Where(i => i.OpCode == OpCodes.Stsfld && ((FieldReference) i.Operand).Name == vib.Name).ToList())
			{
				var after = new[] { il.Create(OpCodes.Ldsfld, vib), il.Create(OpCodes.Ldc_I4_0), il.Create(OpCodes.Cgt_Un), il.Create(OpCodes.Call, setRear) };
				var at = st;
				foreach (var x in after) { il.InsertAfter(at, x); at = x; }
				stores++;
			}
		}
		if (stores < 3) throw new Exception("CurrentVibration stores " + stores);

		// 2. bloom targets: screenSize / 2 -> / 4 (the ldc.r4 2 before each division in CreateTargs)
		var ct = bloom.Methods.Single(m => m.Name == "CreateTargs");
		int halves = 0;
		var cins = ct.Body.Instructions;
		for (int i = 0; i + 1 < cins.Count; i++)
			if (cins[i + 1].OpCode == OpCodes.Div && (cins[i].OpCode == OpCodes.Ldc_R4 && (float) cins[i].Operand == 2f || cins[i].OpCode == OpCodes.Ldc_I4_2))
			{
				if (cins[i].OpCode == OpCodes.Ldc_R4) cins[i].Operand = 4f; else cins[i].OpCode = OpCodes.Ldc_I4_4;
				halves++;
			}
		if (halves != 4) throw new Exception("BloomComponent.CreateTargs: divisions " + halves);

		// 3. pad icons: the Xbox360 GamePadType stored for pads -> DualShock4
		int pads = 0;
		var gpEnum = flibit.Methods.SelectMany(m => m.HasBody ? m.Body.Instructions : Enumerable.Empty<Instruction>())
			.Select(i => (i.Operand as FieldReference)?.FieldType).FirstOrDefault(t => t != null && t.Name.Contains("GamePadType"));
		var gpDef = gpEnum?.Resolve() ?? throw new Exception("GamePadType not found");
		int xbox = Convert.ToInt32(gpDef.Fields.Single(f => f.Name == "Xbox360").Constant), ds4 = Convert.ToInt32(gpDef.Fields.Single(f => f.Name == "DualShock4").Constant);
		foreach (var m in flibit.Methods.Where(m => m.HasBody))
		{
			var ins = m.Body.Instructions;
			for (int i = 0; i + 1 < ins.Count; i++)
				if (i >= 2 && ins[i + 1].OpCode == OpCodes.Stelem_I4 && ins[i].OpCode.Code >= Code.Ldc_I4_M1 && ins[i].OpCode.Code <= Code.Ldc_I4 && LdcValue(ins[i]) == xbox &&
				    ins[i - 2].OpCode == OpCodes.Ldsfld && ((FieldReference) ins[i - 2].Operand).Name == "gamepadTypes")
				{
					ins[i].OpCode = OpCodes.Ldc_I4; ins[i].Operand = ds4;
					pads++;
				}
		}
		if (pads != 1) throw new Exception("flibitPort: Xbox360 pad stores " + pads);
		Console.WriteLine($"   Vita port changes: triggers row ({stores} stores), bloom at 1/4, DualShock4 icons");
		return 1;
	}

	static int LdcValue(Instruction i) => i.OpCode.Code switch
	{
		Code.Ldc_I4_M1 => -1, Code.Ldc_I4_0 => 0, Code.Ldc_I4_1 => 1, Code.Ldc_I4_2 => 2, Code.Ldc_I4_3 => 3, Code.Ldc_I4_4 => 4,
		Code.Ldc_I4_5 => 5, Code.Ldc_I4_6 => 6, Code.Ldc_I4_7 => 7, Code.Ldc_I4_8 => 8,
		Code.Ldc_I4_S => (int) (sbyte) i.Operand, _ => (int) i.Operand,
	};

	// No online play on the Vita (2026-12-22, tester: Quick Match waited forever on a screen it could not leave):
	// the main menu's "Online Multiplayer" row (Main item 1) is taken out. Main.InitMenu drops it from the item array
	// before each return (FNA's CMGameOptions.DropItem); Main.Select and Main.LockedSelect switch on the row index, so
	// there each read of 'selected' is mapped back to the row it was before (CMGameOptions.RowBeforeDrop).
	static int OnlineOffPatch(ModuleDefinition module)
	{
		var main = module.GetType("CharlieWin.menu.levels.Main");
		if (main == null) throw new Exception("OnlineOff: Main not found");
		var init = main.Methods.Single(m => m.Name == "InitMenu");
		IMetadataScope fna = module.GetTypeReferences().First(r => r.Namespace == "Microsoft.Xna.Framework.Graphics" && r.Name == "Texture2D").Scope;
		var opts = new TypeReference("Microsoft.Xna.Framework", "CMGameOptions", module, fna);
		var arrayT = module.ImportReference(typeof(Array));
		var drop = new MethodReference("DropItem", arrayT, opts);
		drop.Parameters.Add(new ParameterDefinition(arrayT)); drop.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
		var before = new MethodReference("RowBeforeDrop", module.TypeSystem.Int32, opts);
		before.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32)); before.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
		var itemField = init.Body.Instructions.Where(i => i.OpCode == OpCodes.Stfld && ((FieldReference) i.Operand).Name == "item").Select(i => (FieldReference) i.Operand).First();
		var il = init.Body.GetILProcessor();
		int rets = 0;
		foreach (var ret in init.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList())
		{
			// the code goes in front of the ret, and branches to the ret now land on its first instruction
			var first = il.Create(OpCodes.Ldarg_0);
			var seq = new[] { first, il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Ldfld, itemField), il.Create(OpCodes.Ldc_I4_1),
			                  il.Create(OpCodes.Call, drop), il.Create(OpCodes.Castclass, itemField.FieldType), il.Create(OpCodes.Stfld, itemField) };
			foreach (var ins in init.Body.Instructions) if (ins.Operand == ret) ins.Operand = first;
			foreach (var s in seq) il.InsertBefore(ret, s);
			rets++;
		}
		int reads = 0;
		foreach (var name in new[] { "Select", "LockedSelect" })
		{
			var m = main.Methods.Single(x => x.Name == name);
			var mil = m.Body.GetILProcessor();
			foreach (var ld in m.Body.Instructions.Where(i => i.OpCode == OpCodes.Ldfld && ((FieldReference) i.Operand).Name == "selected").ToList())
			{
				var after = new[] { mil.Create(OpCodes.Ldc_I4_1), mil.Create(OpCodes.Call, before) };
				mil.InsertAfter(ld, after[0]); mil.InsertAfter(after[0], after[1]);
				reads++;
			}
		}
		if (rets < 1 || reads < 2) throw new Exception($"OnlineOff: {rets} returns, {reads} reads of selected");
		Console.WriteLine($"   online play off: main menu row removed ({rets} returns, {reads} reads of selected mapped)");
		return 3;
	}
	// GamePatch --refs <assembly> <scope>: every type, method and field the assembly uses from <scope> (an assembly
	// name), with full signatures: the surface a replacement for that assembly has to provide (tools/SteamStub).
	// GamePatch --verify <assembly> <scope> <dir>: the same, resolved against the replacement in <dir>; lists what is missing
	static int Refs(string path, string scope, string verifyDir)
	{
		var resolver = new DefaultAssemblyResolver();
		if (verifyDir != null) resolver.AddSearchDirectory(verifyDir);
		resolver.AddSearchDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path)));
		using var m = ModuleDefinition.ReadModule(path, new ReaderParameters { AssemblyResolver = resolver });
		bool In(TypeReference t) { while (t is TypeSpecification ts) t = ts.ElementType; while (t.DeclaringType != null) t = t.DeclaringType; return t.Scope?.Name == scope; }
		if (verifyDir != null)
		{
			int bad = 0;
			foreach (var t in m.GetTypeReferences().Where(In)) if (t.Resolve() == null) { Console.WriteLine("missing type " + t.FullName); bad++; }
			foreach (var r in m.GetMemberReferences().Where(r => In(r.DeclaringType))) if (r.Resolve() == null) { Console.WriteLine("missing " + r.FullName); bad++; }
			Console.WriteLine($"{bad} missing of {m.GetTypeReferences().Count(In) + m.GetMemberReferences().Count(r => In(r.DeclaringType))}");
			return bad == 0 ? 0 : 1;
		}
		foreach (var t in m.GetTypeReferences().Where(In).OrderBy(t => t.FullName)) Console.WriteLine("T " + t.FullName + (t.IsValueType ? " (struct)" : ""));
		foreach (var r in m.GetMemberReferences().Where(r => In(r.DeclaringType)).OrderBy(r => r.FullName)) Console.WriteLine((r is MethodReference ? "M " : "F ") + r.FullName);
		return 0;
	}

	// Bloom off (FNA's CMGameOptions.NoBloom: always, unless CM_NO_BLOOM=0 in env.txt):
	// BloomComponent.Draw draws nothing and FNA's CMBloomMerge.Alias makes every sprite drawn from goal come from
	// the scene, so even the copy into goal (a full-screen pass) is gone. Inserted at the start:
	//   if (CMGameOptions.NoBloom) { CMBloomMerge.Alias(goal, scene); return; }
	static int NoBloomSwitch(ModuleDefinition module)
	{
		var type = module.GetType("Yuki_Win.gameRender.bloom.BloomComponent");
		var draw = type?.Methods.SingleOrDefault(m => m.Name == "Draw" && m.Parameters.Count == 2);
		var quad = type?.Methods.SingleOrDefault(m => m.Name == "DrawFullscreenQuad" && m.Parameters.Count == 5);
		if (draw == null || quad == null) throw new Exception("BloomComponent.Draw/DrawFullscreenQuad not found");
		var tex2d = quad.Parameters[0].ParameterType;   // FNA's scope
		var opts = new TypeReference("Microsoft.Xna.Framework", "CMGameOptions", module, tex2d.Scope);
		var noBloom = new FieldReference("NoBloom", module.TypeSystem.Boolean, opts);
		var mergeType = new TypeReference("Microsoft.Xna.Framework.Graphics", "CMBloomMerge", module, tex2d.Scope);
		var alias = new MethodReference("Alias", module.TypeSystem.Void, mergeType);
		alias.Parameters.Add(new ParameterDefinition(tex2d));
		alias.Parameters.Add(new ParameterDefinition(tex2d));
		var il = draw.Body.GetILProcessor();
		var first = draw.Body.Instructions[0];
		var seq = new[]
		{
			il.Create(OpCodes.Ldsfld, noBloom),
			il.Create(OpCodes.Brfalse, first),
			il.Create(OpCodes.Ldarg_1), il.Create(OpCodes.Ldarg_2),
			il.Create(OpCodes.Call, alias),
			il.Create(OpCodes.Ret),
		};
		foreach (var ins in seq) il.InsertBefore(first, ins);
		Console.WriteLine($"   switch in {draw.FullName}: bloom off (CMGameOptions.NoBloom) draws nothing and aliases goal to the scene");
		return 1;
	}

	// Settings menu: the game's own "window mode" row (fullscreen / windowed / borderless) stays as the original port
	// showed it, but choosing it never reaches ApplyVideoMode, which on the Vita keeps flibitPort.CurrentWindowMode.
	// (Until 2026-12-18 the row was "BLOOM: ON / OFF"; removed for the final build: bloom stays off.)
	//   Select: ApplyVideoMode(..., item[1].selX, ...) gets flibitPort.CurrentWindowMode instead
	static int SettingsMenuPatch(ModuleDefinition module)
	{
		var type = module.GetType("CharlieWin.menu.levels.Settings");
		var flibit = module.GetType("flibitPort") ?? module.Types.Single(t => t.Name == "flibitPort");
		if (type == null) throw new Exception("Settings not found");
		var winMode = flibit.Fields.Single(f => f.Name == "CurrentWindowMode");
		var sel = type.Methods.Single(m => m.Name == "Select");
		var ins = sel.Body.Instructions;
		int n = 0;
		for (int i = 0; i + 4 < ins.Count; i++)
			if (ins[i].OpCode == OpCodes.Ldarg_0 && ins[i + 1].OpCode == OpCodes.Ldfld && ((FieldReference) ins[i + 1].Operand).Name == "item" &&
			    ins[i + 2].OpCode == OpCodes.Ldc_I4_1 && ins[i + 3].OpCode == OpCodes.Ldelem_Ref &&
			    ins[i + 4].OpCode == OpCodes.Ldfld && ((FieldReference) ins[i + 4].Operand).Name == "selX")
			{
				ins[i].OpCode = OpCodes.Ldsfld; ins[i].Operand = winMode;   // keeps branch targets that point at ins[i]
				for (int k = 1; k <= 4; k++) { ins[i + k].OpCode = OpCodes.Nop; ins[i + k].Operand = null; }
				n++;
			}
		if (n != 2) throw new Exception("Settings.Select: item[1].selX " + n);
		Console.WriteLine("   Settings menu: window mode row kept, never applied on the Vita");
		return 1;
	}
	// CM_BLOOM_MERGE=1 (env.txt): BloomComponent.Draw keeps the extract and both blurs but, instead of the combine
	// pass into goal, calls FNA's CMBloomMerge.Merge(goal, scene, renderTarget1): the final colour filter adds the
	// bloom itself (see FNA/src/Graphics/CMBloomMerge.cs). Inserted right before "dev.SetRenderTarget(goalTarg)":
	//   if (Environment.GetEnvironmentVariable("CM_BLOOM_MERGE") == "1") { CMBloomMerge.Merge(goal, scene, renderTarget1); return; }
	static int BloomMergeSwitch(ModuleDefinition module)
	{
		var type = module.GetType("Yuki_Win.gameRender.bloom.BloomComponent");
		var draw = type.Methods.Single(m => m.Name == "Draw" && m.Parameters.Count == 2);
		var rt1 = type.Fields.Single(f => f.Name == "renderTarget1");
		var ins = draw.Body.Instructions;
		// the original "dev.SetRenderTarget(goalTarg)": ldarg.0, ldfld dev, ldarg.1, callvirt SetRenderTarget
		int at = -1;
		for (int i = 3; i < ins.Count; i++)
			if (ins[i].OpCode == OpCodes.Callvirt && ((MethodReference) ins[i].Operand).Name == "SetRenderTarget" &&
			    ins[i - 1].OpCode == OpCodes.Ldarg_1 && ins[i - 2].OpCode == OpCodes.Ldfld && ins[i - 3].OpCode == OpCodes.Ldarg_0)
				at = i - 3;
		if (at < 0) throw new Exception("BloomComponent.Draw: dev.SetRenderTarget(goalTarg) not found");
		var anchor = ins[at];
		// FNA's scope, from the Texture2D type the method already uses
		var tex2d = type.Methods.Single(m => m.Name == "DrawFullscreenQuad" && m.Parameters.Count == 5).Parameters[0].ParameterType;
		var mergeType = new TypeReference("Microsoft.Xna.Framework.Graphics", "CMBloomMerge", module, tex2d.Scope);
		var merge = new MethodReference("Merge", module.TypeSystem.Void, mergeType);
		merge.Parameters.Add(new ParameterDefinition(tex2d));
		merge.Parameters.Add(new ParameterDefinition(tex2d));
		merge.Parameters.Add(new ParameterDefinition(tex2d));
		var corlib = module.TypeSystem.CoreLibrary;
		var getEnv = new MethodReference("GetEnvironmentVariable", module.TypeSystem.String, new TypeReference("System", "Environment", module, corlib));
		getEnv.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
		var strEq = new MethodReference("op_Equality", module.TypeSystem.Boolean, module.TypeSystem.String);
		strEq.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
		strEq.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
		var il = draw.Body.GetILProcessor();
		var seq = new[]
		{
			il.Create(OpCodes.Ldstr, "CM_BLOOM_MERGE"),
			il.Create(OpCodes.Call, getEnv),
			il.Create(OpCodes.Ldstr, "1"),
			il.Create(OpCodes.Call, strEq),
			il.Create(OpCodes.Brfalse, anchor),
			il.Create(OpCodes.Ldarg_1), il.Create(OpCodes.Ldarg_2),
			il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Ldfld, rt1),
			il.Create(OpCodes.Call, merge),
			il.Create(OpCodes.Ret),
		};
		foreach (var s in seq) il.InsertBefore(anchor, s);
		Console.WriteLine($"   switch in {draw.FullName}: CM_BLOOM_MERGE=1 leaves the combine to the final colour filter");
		return 1;
	}

	// Store.Write / Store.Read (game.sav, scores.sav) through FNA's CMSafeSave: write to memory, then .tmp, old file
	// to .bak, .tmp to the file, one at a time and without throwing; read the .bak when the file is missing or empty.
	//   File.Open(...) -> CMSafeSave.Open(...)   File.Exists(...) -> CMSafeSave.Exists(...)
	static int SafeSavePatch(ModuleDefinition module)
	{
		var store = module.GetType("CharlieWin.settings.Store");
		if (store == null) throw new Exception("Store not found");
		TypeReference fileMode = null, fileAccess = null;
		IMetadataScope fnaScope = module.GetTypeReferences().First(r => r.Namespace == "Microsoft.Xna.Framework.Graphics" && r.Name == "Texture2D").Scope;
		var safe = new TypeReference("Microsoft.Xna.Framework", "CMSafeSave", module, fnaScope);
		int opens = 0, exists = 0;
		foreach (var m in store.Methods.Where(m => m.HasBody && (m.Name == "Write" || m.Name == "Read")))
			foreach (var i in m.Body.Instructions)
			{
				if (i.OpCode != OpCodes.Call) continue;
				var r = (MethodReference) i.Operand;
				if (r.DeclaringType.FullName != "System.IO.File") continue;
				if (r.Name == "Open" && r.Parameters.Count == 3)
				{
					fileMode = r.Parameters[1].ParameterType; fileAccess = r.Parameters[2].ParameterType;
					var stream = new TypeReference("System.IO", "Stream", module, r.ReturnType.Scope);
					var open = new MethodReference("Open", stream, safe);
					open.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
					open.Parameters.Add(new ParameterDefinition(fileMode));
					open.Parameters.Add(new ParameterDefinition(fileAccess));
					i.Operand = open; opens++;
				}
				else if (r.Name == "Exists" && r.Parameters.Count == 1)
				{
					var ex = new MethodReference("Exists", module.TypeSystem.Boolean, safe);
					ex.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
					i.Operand = ex; exists++;
				}
			}
		if (opens != 2 || exists != 1) throw new Exception($"Store: File.Open {opens}, File.Exists {exists}");
		Console.WriteLine("   Store.Write/Read: saves through CMSafeSave (temp file + backup)");
		return 1;
	}

	// Game1.UpdateGame: after a suspend (sleep, PS button) open the pause menu, as the game does when it loses focus:
	//   if (CMSystem.ConsumeResume() && !GameStateManager.pause) GameStateManager.Pause(0, IsGuideInduced: false);
	static int PauseOnResumePatch(ModuleDefinition module)
	{
		var game = module.GetType("CharlieWin.Game1");
		var upd = game?.Methods.SingleOrDefault(m => m.Name == "UpdateGame");
		if (upd == null) throw new Exception("Game1.UpdateGame not found");
		var ins = upd.Body.Instructions;
		var pauseF = ins.First(i => i.OpCode == OpCodes.Ldsfld && ((FieldReference) i.Operand).Name == "pause").Operand;
		var pauseM = ins.First(i => i.OpCode == OpCodes.Call && ((MethodReference) i.Operand).Name == "Pause" && ((MethodReference) i.Operand).Parameters.Count == 2).Operand;
		IMetadataScope fnaScope = module.GetTypeReferences().First(r => r.Namespace == "Microsoft.Xna.Framework.Graphics" && r.Name == "Texture2D").Scope;
		var sys = new TypeReference("Microsoft.Xna.Framework", "CMSystem", module, fnaScope);
		var consume = new MethodReference("ConsumeResume", module.TypeSystem.Boolean, sys);
		var il = upd.Body.GetILProcessor();
		var first = ins[0];
		foreach (var x in new[] {
			il.Create(OpCodes.Call, consume), il.Create(OpCodes.Brfalse, first),
			il.Create(OpCodes.Ldsfld, (FieldReference) pauseF), il.Create(OpCodes.Brtrue, first),
			il.Create(OpCodes.Ldc_I4_0), il.Create(OpCodes.Ldc_I4_0), il.Create(OpCodes.Call, (MethodReference) pauseM) })
			il.InsertBefore(first, x);
		Console.WriteLine("   Game1.UpdateGame: pause menu after a suspend (CMSystem.ConsumeResume)");
		return 1;
	}

	// Phone social feed: drawn again only when its content changed (FNA's CMPhoneCache explains why). Inserted at the start:
	//   PlayerSquiddlus.Update(me):  CMPhoneCache.NoteSquid(me.ID, alpha, followers, level, squips, nameStr);
	//   SquidRender.Prepare(gd):     if (CMPhoneCache.SquidUnchanged()) return;
	static int PhoneCachePatch(ModuleDefinition module)
	{
		var sq = module.GetType("CharlieWin.player.squiddlus.PlayerSquiddlus");
		var sr = module.GetType("CharlieWin.player.squiddlus.SquidRender");
		var upd = sq?.Methods.SingleOrDefault(m => m.Name == "Update" && m.Parameters.Count == 1 && m.HasBody);
		var prep = sr?.Methods.SingleOrDefault(m => m.Name == "Prepare" && m.Parameters.Count == 1 && m.HasBody);
		if (upd == null || prep == null) throw new Exception("PlayerSquiddlus.Update / SquidRender.Prepare not found");
		FieldDefinition F(string n) => sq.Fields.SingleOrDefault(f => f.Name == n) ?? throw new Exception("PlayerSquiddlus." + n + " not found");
		var charType = upd.Parameters[0].ParameterType.Resolve();
		var idF = charType?.Fields.SingleOrDefault(f => f.Name == "ID" && f.FieldType.MetadataType == MetadataType.Int32)
			?? throw new Exception("Character.ID not found");
		IMetadataScope fnaScope = module.GetTypeReferences().First(r => r.Namespace == "Microsoft.Xna.Framework.Graphics" && r.Name == "Texture2D").Scope;
		var cache = new TypeReference("Microsoft.Xna.Framework", "CMPhoneCache", module, fnaScope);
		var note = new MethodReference("NoteSquid", module.TypeSystem.Void, cache);
		note.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
		note.Parameters.Add(new ParameterDefinition(module.TypeSystem.Single));
		note.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
		note.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
		note.Parameters.Add(new ParameterDefinition(module.TypeSystem.Object));
		note.Parameters.Add(new ParameterDefinition(module.TypeSystem.Object));
		var same = new MethodReference("SquidUnchanged", module.TypeSystem.Boolean, cache);

		var il = upd.Body.GetILProcessor();
		var first = upd.Body.Instructions[0];
		foreach (var x in new[] {
			il.Create(OpCodes.Ldarg_1), il.Create(OpCodes.Ldfld, module.ImportReference(idF)),
			il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Ldfld, F("alpha")),
			il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Ldfld, F("followers")),
			il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Ldfld, F("level")),
			il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Ldfld, F("squips")),
			il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Ldfld, F("nameStr")),
			il.Create(OpCodes.Call, note) })
			il.InsertBefore(first, x);

		var pil = prep.Body.GetILProcessor();
		var pfirst = prep.Body.Instructions[0];
		foreach (var x in new[] { pil.Create(OpCodes.Call, same), pil.Create(OpCodes.Brfalse, pfirst), pil.Create(OpCodes.Ret) })
			pil.InsertBefore(pfirst, x);
		Console.WriteLine("   phone social feed: SquidRender.Prepare redraws only when the feed changed (CMPhoneCache)");
		return 2 + PhoneMailPatch(module, cache);
	}

	// Phone messages app (FNA's CMPhoneCache explains why):
	//   PlayerCamRender ctor:           CMPhoneCache.PreserveTargets(rTarg);   (before each ret)
	//   PlayerEmail.Prepare(mainTarg):  if (CMPhoneCache.EmailUnchanged(this, readFrame, scroll, fcursor, readScroll, cursor, emails, body)) return;
	//   PlayerLevUp.Prepare, PlayerCamPhone.Prepare: CMPhoneCache.PhoneTargetUsed();
	static int PhoneMailPatch(ModuleDefinition module, TypeReference cache)
	{
		const string ns = "CharlieWin.player.squiddlus.";
		var camR = module.GetType(ns + "PlayerCamRender");
		var mailT = module.GetType(ns + "PlayerEmail");
		var levT = module.GetType(ns + "PlayerLevUp");
		var camT = module.GetType(ns + "PlayerCamPhone");
		if (camR == null || mailT == null || levT == null || camT == null) throw new Exception("phone app types not found");
		var ctor = camR.Methods.Single(m => m.IsConstructor && !m.IsStatic);
		var rTarg = camR.Fields.Single(f => f.Name == "rTarg");
		var mailPrep = mailT.Methods.Single(m => m.Name == "Prepare" && m.HasBody);
		var levPrep = levT.Methods.Where(m => m.Name == "Prepare" && m.HasBody).ToList();
		var camPrep = camT.Methods.Where(m => m.Name == "Prepare" && m.HasBody).ToList();
		if (levPrep.Count == 0 || camPrep.Count == 0) throw new Exception("PlayerLevUp/PlayerCamPhone.Prepare not found");
		FieldDefinition F(string n) => mailT.Fields.SingleOrDefault(f => f.Name == n) ?? throw new Exception("PlayerEmail." + n + " not found");

		var preserve = new MethodReference("PreserveTargets", module.TypeSystem.Void, cache);
		preserve.Parameters.Add(new ParameterDefinition(module.TypeSystem.Object));
		var used = new MethodReference("PhoneTargetUsed", module.TypeSystem.Void, cache);
		var same = new MethodReference("EmailUnchanged", module.TypeSystem.Boolean, cache);
		same.Parameters.Add(new ParameterDefinition(module.TypeSystem.Object));
		for (int k = 0; k < 4; k++) same.Parameters.Add(new ParameterDefinition(module.TypeSystem.Single));
		same.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
		same.Parameters.Add(new ParameterDefinition(module.TypeSystem.Object));
		same.Parameters.Add(new ParameterDefinition(module.TypeSystem.Object));

		// ctor: before each ret (branches to the ret now land on the inserted code)
		var cil = ctor.Body.GetILProcessor();
		foreach (var r in ctor.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList())
		{
			var a = cil.Create(OpCodes.Ldarg_0);
			foreach (var j in ctor.Body.Instructions) if (j.Operand == r) j.Operand = a;
			cil.InsertBefore(r, a);
			cil.InsertBefore(r, cil.Create(OpCodes.Ldfld, rTarg));
			cil.InsertBefore(r, cil.Create(OpCodes.Call, preserve));
		}

		// messages: skip the redraw when nothing changed
		var il = mailPrep.Body.GetILProcessor();
		var first = mailPrep.Body.Instructions[0];
		var seq = new List<Instruction> { il.Create(OpCodes.Ldarg_0) };
		foreach (var n in new[] { "readFrame", "scroll", "fcursor", "readScroll", "cursor", "emails", "body" })
		{
			var f = F(n);
			var want = n == "cursor" ? MetadataType.Int32 : n == "emails" || n == "body" ? f.FieldType.MetadataType : MetadataType.Single;
			if (f.FieldType.MetadataType != want) throw new Exception($"PlayerEmail.{n} has type {f.FieldType}");
			seq.Add(il.Create(OpCodes.Ldarg_0)); seq.Add(il.Create(OpCodes.Ldfld, f));
		}
		seq.Add(il.Create(OpCodes.Call, same)); seq.Add(il.Create(OpCodes.Brfalse, first)); seq.Add(il.Create(OpCodes.Ret));
		foreach (var x in seq) il.InsertBefore(first, x);

		// the other apps that draw into the same targets
		foreach (var m in levPrep.Concat(camPrep))
		{
			var mil = m.Body.GetILProcessor();
			mil.InsertBefore(m.Body.Instructions[0], mil.Create(OpCodes.Call, used));
		}
		Console.WriteLine("   phone messages: PlayerEmail.Prepare redraws only when it changed (CMPhoneCache, preserved targets)");
		return 2 + levPrep.Count + camPrep.Count;
	}

	// Achievements kept and shown inside the game (FNA's CMAchievements explains why):
	//   AchievementDef.Unlock(overRide):  CMAchievements.Award(ID, playerIdx);   (at the start)
	//   Game1.DrawHud, before its last SpriteTools.End():
	//     if (CMAchievements.ToastActive()) {
	//       CMAchievements.ToastLayout(Text.GetStringSpace(ToastLine(0), ToastSize(0) * 0.8f), the same for line 1);
	//       CMAchievements.ToastDraw(SpriteTools.sprite, Game1.nullTex, ScrollManager.screenSize);   (band and icon)
	//       for line 0, 1: Text.DrawText(CMAchievements.ToastLine(line), CMAchievements.ToastPos(ScrollManager.screenSize, line),
	//                                    CMAchievements.ToastColor(line), CMAchievements.ToastSize(line), 0); }
	//   XDKTools.ShowAchievements(idx), whole body: CMAchievements.Open(); the screen runs in MessageMgr (see below)
	static int AchievementsPatch(ModuleDefinition module)
	{
		var defT = module.GetType("CharlieWin.achievements.AchievementDef");
		var game1 = module.GetType("CharlieWin.Game1");
		var scroll = module.GetType("MapEdit.ScrollManager");
		var textT = module.GetType("CharlieWin.text.Text");
		var tools = module.GetType("CharlieWin.SpriteTools");
		var xdk = module.GetType("CharlieWin.xdktools.XDKTools");
		var menuT = module.GetType("CharlieWin.menu.Menu");
		var msgT = module.GetType("CharlieWin.menu.msgs.MessageMgr");
		if (defT == null || game1 == null || scroll == null || textT == null || tools == null || xdk == null || menuT == null || msgT == null)
			throw new Exception("achievement patch: a game type was not found");
		var unlock = defT.Methods.Single(m => m.Name == "Unlock" && m.Parameters.Count == 1 && m.HasBody);
		var idF = defT.Fields.Single(f => f.Name == "ID");
		var pidxF = defT.Fields.Single(f => f.Name == "playerIdx");
		var drawHud = game1.Methods.Single(m => m.Name == "DrawHud" && m.Parameters.Count == 0 && m.HasBody);
		var menuF = game1.Fields.Single(f => f.Name == "menu" && f.IsStatic);
		var nullTexF = game1.Fields.Single(f => f.Name == "nullTex" && f.IsStatic);
		var screenF = scroll.Fields.Single(f => f.Name == "screenSize" && f.IsStatic);
		var drawText = textT.Methods.Single(m => m.Name == "DrawText" && m.Parameters.Count == 5 && m.Parameters[4].ParameterType.MetadataType == MetadataType.Int32);
		var spriteF = tools.Fields.Single(f => f.Name == "sprite" && f.IsStatic);
		var show = xdk.Methods.Single(m => m.Name == "ShowAchievements" && m.Parameters.Count == 1);
		var msgMgrF = menuT.Fields.Single(f => f.Name == "messageMgr");
		var addMsg = msgT.Methods.Single(m => m.Name == "AddMsg" && m.Parameters.Count == 2);
		var sbDraw = msgT.Methods.Single(m => m.Name == "Draw").Body.Instructions
			.Select(i => i.Operand as MethodReference)
			.First(r => r != null && r.Name == "Draw" && r.DeclaringType.Name == "SpriteBatch" && r.Parameters.Count == 3 && r.Parameters[1].ParameterType.Name == "Rectangle");
		var vec2 = screenF.FieldType;
		var sbT = drawText.Parameters[0].ParameterType;
		var colorT = drawText.Parameters[2].ParameterType;
		var rectT = sbDraw.Parameters[1].ParameterType;
		var strArr = addMsg.Parameters[1].ParameterType;
		IMetadataScope fnaScope = module.GetTypeReferences().First(r => r.Namespace == "Microsoft.Xna.Framework.Graphics" && r.Name == "Texture2D").Scope;
		var ach = new TypeReference("Microsoft.Xna.Framework", "CMAchievements", module, fnaScope);
		MethodReference M(string name, TypeReference ret, params TypeReference[] ps)
		{
			var r = new MethodReference(name, ret, ach);
			foreach (var p in ps) r.Parameters.Add(new ParameterDefinition(p));
			return r;
		}
		var I4 = module.TypeSystem.Int32;
		var award = M("Award", module.TypeSystem.Void, I4, I4);
		var tActive = M("ToastActive", module.TypeSystem.Boolean);
		var tLine = M("ToastLine", sbT, I4);
		var tPos = M("ToastPos", vec2, vec2, I4);
		var tColor = M("ToastColor", colorT, I4);
		var tSize = M("ToastSize", module.TypeSystem.Single, I4);
		var strSpace = textT.Methods.Single(m => m.Name == "GetStringSpace" && m.Parameters.Count == 2 && m.Parameters[0].ParameterType.FullName == sbT.FullName);

		// Unlock: at the start
		var uil = unlock.Body.GetILProcessor();
		var ufirst = unlock.Body.Instructions[0];
		foreach (var x in new[] {
			uil.Create(OpCodes.Ldarg_0), uil.Create(OpCodes.Ldfld, idF),
			uil.Create(OpCodes.Ldarg_0), uil.Create(OpCodes.Ldfld, pidxF),
			uil.Create(OpCodes.Call, award) })
			uil.InsertBefore(ufirst, x);

		// DrawHud: the notice, before the last SpriteTools.End() (branches to it now land on the notice)
		var end = drawHud.Body.Instructions.Last(i => i.OpCode == OpCodes.Call && i.Operand is MethodReference r && r.Name == "End" && r.DeclaringType.Name == "SpriteTools");
		var dil = drawHud.Body.GetILProcessor();
		var seq = new List<Instruction>
		{
			dil.Create(OpCodes.Call, tActive), dil.Create(OpCodes.Brfalse, end),
		};
		// the two lines' widths as Text.DrawText measures them (size * 0.8), so icon and text centre together
		for (int line = 0; line < 2; line++)
		{
			seq.Add(dil.Create(OpCodes.Ldc_I4, line)); seq.Add(dil.Create(OpCodes.Call, tLine));
			seq.Add(dil.Create(OpCodes.Ldc_I4, line)); seq.Add(dil.Create(OpCodes.Call, tSize));
			seq.Add(dil.Create(OpCodes.Ldc_R4, 0.8f)); seq.Add(dil.Create(OpCodes.Mul)); seq.Add(dil.Create(OpCodes.Call, strSpace));
		}
		seq.Add(dil.Create(OpCodes.Call, M("ToastLayout", module.TypeSystem.Void, module.TypeSystem.Single, module.TypeSystem.Single)));
		// the band and the achievement's icon
		seq.Add(dil.Create(OpCodes.Ldsfld, spriteF)); seq.Add(dil.Create(OpCodes.Ldsfld, nullTexF)); seq.Add(dil.Create(OpCodes.Ldsfld, screenF));
		seq.Add(dil.Create(OpCodes.Call, M("ToastDraw", module.TypeSystem.Void, spriteF.FieldType, nullTexF.FieldType, vec2)));
		for (int line = 0; line < 2; line++)
		{
			seq.Add(dil.Create(OpCodes.Ldc_I4, line)); seq.Add(dil.Create(OpCodes.Call, tLine));
			seq.Add(dil.Create(OpCodes.Ldsfld, screenF)); seq.Add(dil.Create(OpCodes.Ldc_I4, line)); seq.Add(dil.Create(OpCodes.Call, tPos));
			seq.Add(dil.Create(OpCodes.Ldc_I4, line)); seq.Add(dil.Create(OpCodes.Call, tColor));
			seq.Add(dil.Create(OpCodes.Ldc_I4, line)); seq.Add(dil.Create(OpCodes.Call, tSize));
			seq.Add(dil.Create(OpCodes.Ldc_I4_0)); seq.Add(dil.Create(OpCodes.Call, drawText));   // left-aligned, after the icon
		}
		foreach (var j in drawHud.Body.Instructions) if (j.Operand == end) j.Operand = seq[0];
		foreach (var h in drawHud.Body.ExceptionHandlers) if (h.HandlerEnd == end || h.TryEnd == end) throw new Exception("DrawHud: End() closes a try block");
		foreach (var x in seq) dil.InsertBefore(end, x);
		seq[1].Operand = end;   // the retarget above also caught our own brfalse

		// ShowAchievements: CMAchievements.Open() (the screen; it lives in MessageMgr's place, below)
		var body = show.Body;
		body.Instructions.Clear();
		body.ExceptionHandlers.Clear();
		body.Variables.Clear();
		var sil = body.GetILProcessor();
		sil.Append(sil.Create(OpCodes.Call, M("Open", module.TypeSystem.Void)));
		sil.Append(sil.Create(OpCodes.Ret));

		// MessageMgr while the screen is open:
		//   GetActive():  if (CMAchievements.IsOpen()) return true;
		//   Update():     if (CMAchievements.IsOpen()) { CMAchievements.ScreenUpdate(); return; }
		//   Draw():       if (CMAchievements.IsOpen()) { CMAchievements.ScreenDraw(SpriteTools.sprite, Game1.nullTex);
		//                   for (i = 0; i < TextCount(); i++) Text.DrawText(TextStr(i), TextPos(i), TextColor(i), TextSize(i), TextAlign(i));
		//                   return; }
		var isOpen = M("IsOpen", module.TypeSystem.Boolean);
		var getActive = msgT.Methods.Single(m => m.Name == "GetActive" && m.HasBody);
		var mUpdate = msgT.Methods.Single(m => m.Name == "Update" && m.Parameters.Count == 0 && m.HasBody);
		var mDraw = msgT.Methods.Single(m => m.Name == "Draw" && m.Parameters.Count == 0 && m.HasBody);
		{
			var gil = getActive.Body.GetILProcessor(); var f0 = getActive.Body.Instructions[0];
			foreach (var x in new[] { gil.Create(OpCodes.Call, isOpen), gil.Create(OpCodes.Brfalse, f0), gil.Create(OpCodes.Ldc_I4_1), gil.Create(OpCodes.Ret) })
				gil.InsertBefore(f0, x);
		}
		{
			var uil2 = mUpdate.Body.GetILProcessor(); var f0 = mUpdate.Body.Instructions[0];
			foreach (var x in new[] { uil2.Create(OpCodes.Call, isOpen), uil2.Create(OpCodes.Brfalse, f0), uil2.Create(OpCodes.Call, M("ScreenUpdate", module.TypeSystem.Void)), uil2.Create(OpCodes.Ret) })
				uil2.InsertBefore(f0, x);
		}
		{
			var texT = nullTexF.FieldType;
			var sDraw = M("ScreenDraw", module.TypeSystem.Void, spriteF.FieldType, texT);
			var iv = new VariableDefinition(I4);
			mDraw.Body.Variables.Add(iv);
			mDraw.Body.InitLocals = true;
			var wil = mDraw.Body.GetILProcessor(); var f0 = mDraw.Body.Instructions[0];
			var cond = wil.Create(OpCodes.Ldloc, iv);
			var loop = wil.Create(OpCodes.Ldloc, iv);
			var seq2 = new List<Instruction>
			{
				wil.Create(OpCodes.Call, isOpen), wil.Create(OpCodes.Brfalse, f0),
				wil.Create(OpCodes.Ldsfld, spriteF), wil.Create(OpCodes.Ldsfld, nullTexF), wil.Create(OpCodes.Call, sDraw),
				wil.Create(OpCodes.Ldc_I4_0), wil.Create(OpCodes.Stloc, iv), wil.Create(OpCodes.Br, cond),
				loop, wil.Create(OpCodes.Call, M("TextStr", sbT, I4)),
				wil.Create(OpCodes.Ldloc, iv), wil.Create(OpCodes.Call, M("TextPos", vec2, I4)),
				wil.Create(OpCodes.Ldloc, iv), wil.Create(OpCodes.Call, M("TextColor", colorT, I4)),
				wil.Create(OpCodes.Ldloc, iv), wil.Create(OpCodes.Call, M("TextSize", module.TypeSystem.Single, I4)),
				wil.Create(OpCodes.Ldloc, iv), wil.Create(OpCodes.Call, M("TextAlign", I4, I4)),
				wil.Create(OpCodes.Call, drawText),
				wil.Create(OpCodes.Ldloc, iv), wil.Create(OpCodes.Ldc_I4_1), wil.Create(OpCodes.Add), wil.Create(OpCodes.Stloc, iv),
				cond, wil.Create(OpCodes.Call, M("TextCount", I4)), wil.Create(OpCodes.Blt, loop),
				wil.Create(OpCodes.Ret),
			};
			foreach (var x in seq2) wil.InsertBefore(f0, x);
		}		Console.WriteLine("   achievements: kept in achievements.txt, notice in DrawHud, screen from XDKTools.ShowAchievements in MessageMgr (CMAchievements)");
		return 3;
	}

	// End-of-level results laid out for 960x544 (FNA's CMPostScreen explains why). In PlayerMgr, around each
	//   player.postScreen.Draw(orig)  ->  postScreen, CMPostScreen.Orig(orig); CMPostScreen.Begin(SpriteTools.sprite);
	//                                     Draw; CMPostScreen.End(SpriteTools.sprite);
	static int PostScreenPatch(ModuleDefinition module)
	{
		var mgr = module.GetType("CharlieWin.player.PlayerMgr");
		var tools = module.GetType("CharlieWin.SpriteTools");
		if (mgr == null || tools == null) throw new Exception("PlayerMgr / SpriteTools not found");
		var spriteF = tools.Fields.Single(f => f.Name == "sprite" && f.IsStatic);
		IMetadataScope fnaScope = module.GetTypeReferences().First(r => r.Namespace == "Microsoft.Xna.Framework.Graphics" && r.Name == "Texture2D").Scope;
		var ps = new TypeReference("Microsoft.Xna.Framework", "CMPostScreen", module, fnaScope);
		int n = 0;
		foreach (var m in mgr.Methods.Where(m => m.HasBody))
		{
			var calls = m.Body.Instructions.Where(i => (i.OpCode == OpCodes.Callvirt || i.OpCode == OpCodes.Call) && i.Operand is MethodReference r &&
				r.Name == "Draw" && r.DeclaringType.Name == "PlayerPostScreen" && r.Parameters.Count == 1).ToList();
			foreach (var call in calls)
			{
				var target = (MethodReference) call.Operand;
				var vec2 = target.Parameters[0].ParameterType;
				var orig = new MethodReference("Orig", vec2, ps); orig.Parameters.Add(new ParameterDefinition(vec2));
				var begin = new MethodReference("Begin", module.TypeSystem.Void, ps); begin.Parameters.Add(new ParameterDefinition(spriteF.FieldType));
				var end = new MethodReference("End", module.TypeSystem.Void, ps); end.Parameters.Add(new ParameterDefinition(spriteF.FieldType));
				var il = m.Body.GetILProcessor();
				il.InsertBefore(call, il.Create(OpCodes.Call, orig));
				il.InsertBefore(call, il.Create(OpCodes.Ldsfld, spriteF));
				il.InsertBefore(call, il.Create(OpCodes.Call, begin));
				il.InsertAfter(call, il.Create(OpCodes.Call, end));
				il.InsertAfter(call, il.Create(OpCodes.Ldsfld, spriteF));
				n++;
			}
		}
		if (n == 0) throw new Exception("PlayerMgr: no call to PlayerPostScreen.Draw");

		// The banners of map.postScreen (READY / FIGHT / results title / OBLITERATED when the band is wiped out, the last
		// at twice its size: 1024 px wide) are placed for 1280x720 around the screen's centre. In Game1.DrawHud:
		//   map.postScreen.Draw()  ->  CMPostScreen.BeginCentered(SpriteTools.sprite); Draw; CMPostScreen.EndCentered(...)
		// and in PostScreen.Draw the full-screen black fade's Rectangle comes from CMPostScreen.FullRect (same 4 ints).
		var game1 = module.GetType("CharlieWin.Game1");
		var hud = game1?.Methods.SingleOrDefault(m => m.Name == "DrawHud" && m.HasBody);
		var psType = module.GetType("CharlieWin.map.PostScreen");
		var psDraw = psType?.Methods.SingleOrDefault(m => m.Name == "Draw" && m.Parameters.Count == 0 && m.HasBody);
		if (hud == null || psDraw == null) throw new Exception("Game1.DrawHud / PostScreen.Draw not found");
		var bc = new MethodReference("BeginCentered", module.TypeSystem.Void, ps); bc.Parameters.Add(new ParameterDefinition(spriteF.FieldType));
		var ec = new MethodReference("EndCentered", module.TypeSystem.Void, ps); ec.Parameters.Add(new ParameterDefinition(spriteF.FieldType));
		var hc = hud.Body.Instructions.Where(i => (i.OpCode == OpCodes.Callvirt || i.OpCode == OpCodes.Call) && i.Operand is MethodReference r &&
			r.Name == "Draw" && r.DeclaringType.FullName == psType.FullName && r.Parameters.Count == 0).ToList();
		if (hc.Count != 1) throw new Exception("Game1.DrawHud: PostScreen.Draw calls " + hc.Count);
		LongBranches(hud.Body);
		var hil = hud.Body.GetILProcessor();
		hil.InsertBefore(hc[0], hil.Create(OpCodes.Ldsfld, spriteF));
		hil.InsertBefore(hc[0], hil.Create(OpCodes.Call, bc));
		hil.InsertAfter(hc[0], hil.Create(OpCodes.Call, ec));
		hil.InsertAfter(hc[0], hil.Create(OpCodes.Ldsfld, spriteF));
		var rects = psDraw.Body.Instructions.Where(i => i.OpCode == OpCodes.Newobj && i.Operand is MethodReference r &&
			r.DeclaringType.Name == "Rectangle" && r.Parameters.Count == 4).ToList();
		// the banner's source rectangle is a local (initialised in place, not newobj): the fade is the last newobj
		if (rects.Count < 1) throw new Exception("PostScreen.Draw: no new Rectangle");
		var fade = rects.Last();
		var rectT = ((MethodReference) fade.Operand).DeclaringType;
		var full = new MethodReference("FullRect", rectT, ps);
		for (int k = 0; k < 4; k++) full.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
		fade.OpCode = OpCodes.Call; fade.Operand = full;
		Console.WriteLine($"   PostScreen.Draw: {rects.Count} new Rectangle, the last -> CMPostScreen.FullRect");
		Console.WriteLine("   post screen banners (OBLITERATED...): drawn as on 1280x720 about the centre (CMPostScreen.BeginCentered)");
		Console.WriteLine($"   end-of-level results: drawn as on 1280x720, scaled and centred ({n} call(s), CMPostScreen)");
		return 1;
	}

	// CM_CALLPROF=1: FNA's CMCallProf.Enter/Exit around every call to the game's own methods inside Game1's main
	// loop methods (Update, UpdateGame, Draw, DrawGame, DrawHud). Names go in at the start of Game1's constructor.
	// short branches (1-byte offsets) would not reach over inserted code; Cecil writes them as they are, silently wrong
	static readonly Dictionary<Code, OpCode> LongForm = new Dictionary<Code, OpCode>
	{
		[Code.Br_S] = OpCodes.Br, [Code.Brfalse_S] = OpCodes.Brfalse, [Code.Brtrue_S] = OpCodes.Brtrue, [Code.Beq_S] = OpCodes.Beq,
		[Code.Bge_S] = OpCodes.Bge, [Code.Bgt_S] = OpCodes.Bgt, [Code.Ble_S] = OpCodes.Ble, [Code.Blt_S] = OpCodes.Blt,
		[Code.Bne_Un_S] = OpCodes.Bne_Un, [Code.Bge_Un_S] = OpCodes.Bge_Un, [Code.Bgt_Un_S] = OpCodes.Bgt_Un,
		[Code.Ble_Un_S] = OpCodes.Ble_Un, [Code.Blt_Un_S] = OpCodes.Blt_Un, [Code.Leave_S] = OpCodes.Leave,
	};

	static void LongBranches(MethodBody body)
	{
		foreach (var i in body.Instructions)
			if (LongForm.TryGetValue(i.OpCode.Code, out var op)) i.OpCode = op;
	}

	// Mono's LLVM backend ends the block after a call to a method that never returns (only throws): no code may follow it
	static bool Returns(MethodReference r)
	{
		var d = r.Resolve();
		if (d == null || !d.HasBody) return true;
		return d.Body.Instructions.Any(i => i.OpCode == OpCodes.Ret);
	}

	static int CallProfPatch(ModuleDefinition module)
	{
		var game = module.GetType("CharlieWin.Game1");
		IMetadataScope fnaScope = module.GetTypeReferences().First(r => r.Namespace == "Microsoft.Xna.Framework.Graphics" && r.Name == "Texture2D").Scope;
		var prof = new TypeReference("Microsoft.Xna.Framework", "CMCallProf", module, fnaScope);
		var enter = new MethodReference("Enter", module.TypeSystem.Void, prof); enter.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
		var exit = new MethodReference("Exit", module.TypeSystem.Void, prof); exit.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
		var name = new MethodReference("Name", module.TypeSystem.Void, prof);
		name.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32)); name.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
		var names = new List<(int, string)>();
		int id = 0;
		foreach (var mn in new[] { "Update", "DrawGame", "DrawHud" })   // UpdateGame and Draw: Mono's LLVM rejects them with timed call sites
		{
			var m = game.Methods.Single(x => x.Name == mn && x.HasBody && !x.IsStatic && (mn != "Update" && mn != "Draw" || x.Parameters.Count == 1));
			var il = m.Body.GetILProcessor();
			var calls = m.Body.Instructions.Where(i => (i.OpCode == OpCodes.Call || i.OpCode == OpCodes.Callvirt) &&
				((MethodReference) i.Operand).DeclaringType.Scope == module && !((MethodReference) i.Operand).Name.StartsWith("get_") && Returns((MethodReference) i.Operand)).ToList();
			if (calls.Any(c => c.Next != null && c.Next.OpCode == OpCodes.Ret && false)) { }
			foreach (var c in calls)
			{
				var r = (MethodReference) c.Operand;
				names.Add((id, mn + ">" + r.DeclaringType.Name + "." + r.Name));
				var e1 = il.Create(OpCodes.Ldc_I4, id); var e2 = il.Create(OpCodes.Call, enter);
				var x1 = il.Create(OpCodes.Ldc_I4, id); var x2 = il.Create(OpCodes.Call, exit);
				var at = c; while (at.Previous != null && at.Previous.OpCode.OpCodeType == OpCodeType.Prefix) at = at.Previous;   // constrained./tail. stay next to the call
				// a branch to the call (or its prefix) must now land on Enter
				foreach (var j in m.Body.Instructions) { if (j.Operand == at) j.Operand = e1; else if (j.Operand is Instruction[] arr) for (int q = 0; q < arr.Length; q++) if (arr[q] == at) arr[q] = e1; }
				foreach (var h in m.Body.ExceptionHandlers) { if (h.TryStart == at) h.TryStart = e1; if (h.HandlerStart == at) h.HandlerStart = e1; if (h.TryEnd == at) h.TryEnd = e1; if (h.HandlerEnd == at) h.HandlerEnd = e1; if (h.FilterStart == at) h.FilterStart = e1; }
				il.InsertBefore(at, e1); il.InsertAfter(e1, e2);
				il.InsertAfter(c, x1); il.InsertAfter(x1, x2);
				id++;
			}
		}
		// UpdateGame: time the game methods it calls from inside (entry .. each ret) instead
		var ug = game.Methods.Single(x => x.Name == "UpdateGame");
		var seen = new HashSet<MethodDefinition>();
		foreach (var c in ug.Body.Instructions.Where(i => i.OpCode == OpCodes.Call || i.OpCode == OpCodes.Callvirt))
		{
			var mr = (MethodReference) c.Operand;
			if (mr.DeclaringType.Scope != module) continue;
			var d = mr.Resolve();
			if (d == null || d.Module != module || !d.HasBody || d.Body.Instructions.Count < 8 || d.Name.StartsWith("get_") || d == ug || !seen.Add(d)) continue;
			if (d.Body.ExceptionHandlers.Count > 0 || !Returns(d)) continue;
			names.Add((id, "UpdateGame>" + d.DeclaringType.Name + "." + d.Name));
			var bil = d.Body.GetILProcessor();
			var rets = d.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList();
			foreach (var r in rets)
			{
				// Exit goes before the ret; branches to the ret now land on Exit
				var x1 = bil.Create(OpCodes.Ldc_I4, id); var x2 = bil.Create(OpCodes.Call, exit);
				foreach (var j in d.Body.Instructions) { if (j.Operand == r) j.Operand = x1; else if (j.Operand is Instruction[] arr) for (int q = 0; q < arr.Length; q++) if (arr[q] == r) arr[q] = x1; }
				bil.InsertBefore(r, x1); bil.InsertAfter(x1, x2);
			}
			var f0 = d.Body.Instructions[0];
			bil.InsertBefore(f0, bil.Create(OpCodes.Ldc_I4, id));
			bil.InsertBefore(f0, bil.Create(OpCodes.Call, enter));
			id++;
		}		var ctor = game.Methods.Single(m => m.IsConstructor && !m.IsStatic && m.Parameters.Count == 0);
		var cil = ctor.Body.GetILProcessor();
		var first = ctor.Body.Instructions[0];
		foreach (var (i, s) in names)
		{
			cil.InsertBefore(first, cil.Create(OpCodes.Ldc_I4, i));
			cil.InsertBefore(first, cil.Create(OpCodes.Ldstr, s));
			cil.InsertBefore(first, cil.Create(OpCodes.Call, name));
		}
		Console.WriteLine($"   CM_CALLPROF: {id} call sites in Game1's main loop timed");
		return 1;
	}
}
