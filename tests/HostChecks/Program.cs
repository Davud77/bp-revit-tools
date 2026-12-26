using Autodesk.Revit.UI;

var assembly = typeof(BotPlus.RT.Application).Assembly.Location;
foreach (var file in new[] { "modules/codex-mcp/plugin/BP.Revit.AI.dll", "modules/ac2revit/dist/Revit2026/Ac2Revit.dll", "modules/ac2revit/dist/Revit2026/BotPlus.Ac2Revit.Core.dll", "modules/ov/HeatLossViewer.dll", "modules/openings/BotPlus.Openings.dll", "modules/eom/BotPlus.Eom.dll", "modules/hotkeys/BotPlus.Hotkeys.dll" })
{
    var target = Path.Combine(Path.GetDirectoryName(assembly)!, file);
    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
    File.Copy(assembly, target, true);
}
var app = new UIControlledApplication();
var host = new BotPlus.RT.Application();
if (host.OnStartup(app) != Result.Succeeded) throw new Exception("Startup failed " + string.Join(", ", State.Errors));
if (!app.Tabs.SetEquals(["BotPlus RT"]) || app.Panels[0] != "BotPlus")
    throw new Exception("The host must create one ribbon tab with BotPlus at the start");
if (!app.Panels.TakeLast(4).SequenceEqual(["Виды", "Листы", "Копирование", "Горячие клавиши"]))
    throw new Exception("Unexpected position of Sheets panel");
if (!RibbonPanel.Buttons.Where(id => id is "BotPlusViewManager" or "BotPlusViewRange" or "BotPlusSystems")
    .SequenceEqual(["BotPlusViewManager", "BotPlusViewRange", "BotPlusSystems"]))
    throw new Exception("Incorrect view commands");
if (RibbonPanel.Buttons.Count(id => id == "BotPlusSystems") != 1) throw new Exception("Missing system filter");
if (!RibbonPanel.Buttons.Where(id => id.StartsWith("BotPlusSheet")).SequenceEqual(
    ["BotPlusSheetManager", "BotPlusSheetStamp", "BotPlusSheetExport"]))
    throw new Exception("Incorrect sheet commands");
if (!RibbonPanel.Buttons.Where(id => id.EndsWith("Tags")).SequenceEqual(
    ["BotPlusMatchTags", "BotPlusCopyTags", "BotPlusAutoTags", "BotPlusNormalizeTags"]))
    throw new Exception("Incorrect tag commands");
if (!BotPlus.RT.ViewportTitles.Active) throw new Exception("Missing viewport handler");
host.OnShutdown(app);
if (BotPlus.RT.ViewportTitles.Active) throw new Exception("Viewport handler still active");
if (!State.Calls.SequenceEqual(new[] { "start:mcp", "start:ac2revit", "start:ov", "start:openings", "start:ugo", "start:eom", "start:hotkeys", "stop:hotkeys", "stop:eom", "stop:ugo", "stop:openings", "stop:ov", "stop:ac2revit", "stop:mcp" }))
    throw new Exception("Incorrect module order");
Console.WriteLine("PASS host loads modules in ribbon order and shuts down in reverse order");
if(BotPlus.RT.TagCopyOptions.Current!=BotPlus.RT.TagCopyScope.Family)throw new Exception("Tag copying must default to family");
if(BotPlus.RT.TagCopyOptions.Labels.Count!=3||BotPlus.RT.TagCopyOptions.Current!=BotPlus.RT.TagCopyScope.Family)throw new Exception("Incorrect tag scope selector");
BotPlus.RT.TagCopyOptions.SelectedIndex=1;
if(BotPlus.RT.TagCopyOptions.Current!=BotPlus.RT.TagCopyScope.Category)throw new Exception("Category scope not selected");
BotPlus.RT.TagCopyOptions.SelectedIndex=2;
if(BotPlus.RT.TagCopyOptions.Current!=BotPlus.RT.TagCopyScope.All)throw new Exception("All scope not selected");
BotPlus.RT.TagCopyOptions.SelectedIndex=-1;
if(BotPlus.RT.TagCopyOptions.Current!=BotPlus.RT.TagCopyScope.Family)throw new Exception("Invalid scope must fall back to family");
BotPlus.RT.TagCopyOptions.SelectedIndex=2;BotPlus.RT.TagCopyOptions.Reset();
if(BotPlus.RT.TagCopyOptions.Current!=BotPlus.RT.TagCopyScope.Family)throw new Exception("Tag scope did not reset to family");
Console.WriteLine("PASS tag copy selector defaults to family, switches scopes and resets on startup");
var normal=(X:1/Math.Sqrt(3),Y:1/Math.Sqrt(3),Z:1/Math.Sqrt(3));
var right=(X:1/Math.Sqrt(2),Y:-1/Math.Sqrt(2),Z:0.0);
var up=(X:1/Math.Sqrt(6),Y:1/Math.Sqrt(6),Z:-2/Math.Sqrt(6));
var depthOnly=(normal.X*1000,normal.Y*1000,normal.Z*1000);
if(BotPlus.RT.TagViewGeometry.Distance(depthOnly,right,up)>1e-9)throw new Exception("Annotation depth treated as visible movement");
var moved=(depthOnly.Item1+right.X*3+up.X*4,depthOnly.Item2+right.Y*3+up.Y*4,depthOnly.Item3+right.Z*3+up.Z*4);
if(Math.Abs(BotPlus.RT.TagViewGeometry.Distance(moved,right,up)-5)>1e-9)throw new Exception("Axonometric visible movement not detected");
if(BotPlus.RT.TagViewGeometry.Distance((0,0,1000),(1,0,0),(0,1,0))!=0)throw new Exception("Plan depth not ignored");
var projectedEnd=BotPlus.RT.TagViewGeometry.Project(moved,right,up);
if(Math.Abs(projectedEnd.X-3*right.X-4*up.X)>1e-9 ||
   Math.Abs(projectedEnd.Y-3*right.Y-4*up.Y)>1e-9 ||
   Math.Abs(projectedEnd.Z-3*right.Z-4*up.Z)>1e-9)
    throw new Exception("Free leader end retained annotation depth or lost its visible offset");
Console.WriteLine("PASS tag projection ignores depth and detects visible movement on axonometric views and plans");
State.Calls.Clear(); State.FailAc2Revit = true;
if (host.OnStartup(app) != Result.Failed) throw new Exception("Failure not propagated");
host.OnShutdown(app); // Cleanup must be idempotent after a failed startup.
if (!State.Calls.SequenceEqual(new[] { "start:mcp", "start:ac2revit", "stop:ac2revit", "stop:mcp" }) || State.Errors.Count != 1)
    throw new Exception("Partial startup did not clean up correctly");
Console.WriteLine("PASS partial startup failure cleans up handlers and reports the failure once");

State.Calls.Clear();
var configuredApp = new UIControlledApplication();
BotPlus.Shared.BotPlusSettings.HiddenPanels.UnionWith(["MCP", "Ac2Revit", "Отверстия", "ЭОМ", "Марки", "Спецификации", "Виды", "Листы", "Копирование", "Горячие клавиши"]);
if (host.OnStartup(configuredApp) != Result.Succeeded) throw new Exception("Disabled module started");
if (BotPlus.RT.ViewportTitles.Active) throw new Exception("Hidden Views registered viewport handler");
host.OnShutdown(configuredApp);
if (!State.Calls.SequenceEqual(new[] { "start:ov", "start:ugo", "stop:ugo", "stop:ov" }) || !configuredApp.Panels.SequenceEqual(new[] { "BotPlus", "Избранное" }))
    throw new Exception("Disabled modules were started or the host panels are missing");
Console.WriteLine("PASS host skips disabled modules and keeps the BotPlus panel");

var filter = new BotPlus.RT.SelectionFilters([
    new(1, "Трубы", "Труба", ["ADSK_Водопровод_В1"], ["Ø25"]),
    new(2, "Трубы", "Труба", ["Т3"], ["Ø100"]),
    new(3, "Переходы", "Переход", ["ADSK_Водопровод_В1", "Т3"], ["Ø25", "Ø100"]),
    new(4, "Воздуховоды", "Канал", ["П1"], ["400×200"]),
    new(5, "Стены", "Базовая стена", [], [])
]);
void Expect(params long[] ids)
{
    if (!filter.Result().SequenceEqual(ids)) throw new Exception("Unexpected selection");
}
filter.Choices[0].UnionWith(["Трубы", "Переходы"]);
filter.Choices[2].Add("ADSK_Водопровод_В1");
filter.Choices[1].Add("Труба");
Expect(1);
filter.Choices[1].Add("Переход");
Expect(1,3);
if (!filter.Options(3).SequenceEqual([("Ø25",2),("Ø100",1)])) throw new Exception("Size counts");
filter.Choices[3].Add("Ø100");
Expect(3);
filter.Choices[2].Add("Т3");
Expect(2,3);
filter.Choices[3].Add("Ø25");
Expect(1,2,3);
filter.Reset();
Expect(1,2,3,4,5);
filter.Choices[3].Add("400×200");
Expect(4);
filter.Reset();
filter.Choices[2].Add("Без системы");
Expect(5);
Console.WriteLine("PASS selection filters, multi-system fittings, dimensions, reset");
var names = new Dictionary<long,string> { [1] = "Вода", [2] = "Трубы" };
var plan = new BotPlus.RT.ViewManagerRow(1, "Этаж", "План", "01", "ОВ", "А1", "", names);
plan.Assigned.Add(1);
plan.SetFilter(1, true);
if (plan.State != "" || !plan.Matches("вода", "План", "01", "ОВ", 1, 1) ||
    plan.Matches("", null, null, null, 2, null)) throw new Exception("View selection");
plan.SetFilter(2, true);
plan.SetFilter(1, false);
if (plan.FilterNames != "Трубы" || plan.HasFilter(1) || plan.Changes.Count != 2) throw new Exception("Pending filters");
plan.SetFilter(2, false);
plan.SetFilter(1, true);
var locked = new BotPlus.RT.ViewManagerRow(2, "Вид", "", "", "", "", "Шаблон", names);
locked.SetFilter(1, true);
if (locked.HasFilter(1) || plan.State != "") throw new Exception("Filter restrictions or undo");
Console.WriteLine("PASS view manager filters, placement, restrictions, undo");
