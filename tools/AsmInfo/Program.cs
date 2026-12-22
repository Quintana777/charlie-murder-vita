// AsmInfo: closure <dir1;dir2...> <entry.dll...>  -> prints the assembly reference closure (file names), missing refs to stderr
//          pinvokes <file...>                       -> prints "module<TAB>entry" for every P/Invoke in the files
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

static class P
{
    static int Main(string[] a)
    {
        if (a[0] == "closure")
        {
            var dirs = a[1].Split(';');
            var seen = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var q = new Queue<string>(a.Skip(2));
            while (q.Count > 0)
            {
                var f = q.Dequeue();
                using var pe = new PEReader(File.OpenRead(f));
                var md = pe.GetMetadataReader();
                var self = md.GetString(md.GetAssemblyDefinition().Name);
                if (seen.ContainsKey(self)) continue;
                seen[self] = f;
                foreach (var h in md.AssemblyReferences)
                {
                    var n = md.GetString(md.GetAssemblyReference(h).Name);
                    if (seen.ContainsKey(n)) continue;
                    string hit = null;
                    foreach (var d in dirs)
                        foreach (var ext in new[] { ".dll", ".exe" })
                            if (hit == null && File.Exists(Path.Combine(d, n + ext))) hit = Path.Combine(d, n + ext);
                    if (hit == null) { Console.Error.WriteLine("MISSING " + n + " (from " + self + ")"); continue; }
                    q.Enqueue(hit);
                }
            }
            foreach (var kv in seen) Console.WriteLine(kv.Value);
            return 0;
        }
        if (a[0] == "pinvokes")
        {
            foreach (var f in a.Skip(1))
            {
                using var pe = new PEReader(File.OpenRead(f));
                var md = pe.GetMetadataReader();
                foreach (var mh in md.MethodDefinitions)
                {
                    var m = md.GetMethodDefinition(mh);
                    var imp = m.GetImport();
                    if (imp.Module.IsNil) continue;
                    var mod = md.GetString(md.GetModuleReference(imp.Module).Name);
                    var entry = imp.Name.IsNil ? md.GetString(m.Name) : md.GetString(imp.Name);
                    if (string.IsNullOrEmpty(entry)) entry = md.GetString(m.Name);
                    Console.WriteLine(Path.GetFileName(f) + "\t" + mod + "\t" + entry);
                }
            }
            return 0;
        }
        return 1;
    }
}
