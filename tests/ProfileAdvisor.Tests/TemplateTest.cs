using Coolant.Hardware;
static class TemplateTest { public static void Run() {
  var tpl = (string)typeof(AppRuleStore).GetField("Template", System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!.GetRawConstantValue()!;
  var (r, e) = AppRuleStore.Parse(tpl, 0x53);
  Console.WriteLine($"plantilla: {r.Count} reglas, error={e}, {r[0].Name} {string.Join(",", r[0].Processes)} {r[0].Profile}");
  var tpl2 = tpl.Replace("// , {", ", {");
  (r, e) = AppRuleStore.Parse(tpl2, 0x53);
  Console.WriteLine($"plantilla con la de compilar: {r.Count} reglas, error={e}, {r[1].MinCpuPercent}");
}}
