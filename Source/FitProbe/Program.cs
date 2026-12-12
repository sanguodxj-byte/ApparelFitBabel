using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using UniversalApparelCrossFit;
using Verse;

if (args.Length < 2) throw new ArgumentException("FitProbe <mod root> <game assemblies> [check]");
AssemblyLoadContext.Default.Resolving += (context, name) =>
{
    string file = Path.Combine(args[1],name.Name+".dll");
    return File.Exists(file) ? context.LoadFromAssemblyPath(file) : null;
};
Run(args[0], args.Length > 2 ? args[2] : "serve");

[MethodImpl(MethodImplOptions.NoInlining)]
static void Run(string root, string mode)
{
    ProfileDatabase.Load(root,true);
    if (!ProfileDatabase.Loaded) throw new InvalidDataException("No profile database");
    if (mode=="check") { Checks.Run(); return; }
    if (mode=="catalog") { CatalogChecks.Run(root); return; }
    var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    string line;
    while ((line=Console.ReadLine()) != null)
    {
        try
        {
            var req = JsonSerializer.Deserialize<Request>(line,json);
            if (FitRules.NativeOnly(req.Target,req.Source))
            {
                Console.WriteLine(JsonSerializer.Serialize(new { nativeOnly=true, error="Human wearing mod apparel uses native graphics" }));
                continue;
            }
            var src = ProfileDatabase.Races[req.Source];
            var dst = ProfileDatabase.Races[req.Target];
            var ds = dst.Profiles[req.Body];
            string bt = req.Variants == null ? req.SourceBody :
                FitRules.Select(req.Apparel,src,req.Target,req.Body,ds,req.Variants.Contains,req.Preferred);
            if (bt == null || (req.Variants != null && !req.Variants.Contains(bt)))
                throw new InvalidDataException("No matching source variant");
            var ss = src.Profiles[bt];
            var rot = req.Direction switch {
                "north"=>Rot4.North, "south"=>Rot4.South, "east"=>Rot4.East, "west"=>Rot4.West,
                _=>throw new InvalidDataException("Unknown direction") };
            var tune = req.Tuning ?? ProfileDatabase.ResolveTuning(req.Apparel,req.Target,req.Body,out _,req.Source);
            var local = req.Region ?? FitRules.Override(req.Apparel,req.Target,req.Body)?.For(rot);
            var garment = FitRules.For(req.Apparel);
            bool native = req.Target==req.Source && bt==req.Body &&
                !ProfileDatabase.HasExplicitTargetRaceTuning(req.Apparel,req.Target);
            float aspect = req.Aspect ?? (dst.DrawScaleX/dst.DrawScaleZ);
            var grid = FitSolver.Build(ss.ForRot(rot),ds.ForRot(rot),ss.WaistFrac,ds.WaistFrac,rot,
                aspect,1f,rot==Rot4.West,native ? 0 : req.Strength,req.Stiffness,native ? null : tune,
                garment,bt,local);
            float[] xyuv = new float[4*grid.UV.Length];
            for (int i=0;i<grid.UV.Length;i++)
            {
                xyuv[4*i] = grid.Vertices[i].x/aspect+.5f;
                xyuv[4*i+1] = .5f-grid.Vertices[i].z;
                xyuv[4*i+2] = grid.UV[i].x;
                xyuv[4*i+3] = 1-grid.UV[i].y;
            }
            Console.WriteLine(JsonSerializer.Serialize(new { bt, garment.Kind, xyuv,
                indices=grid.Triangles, map=req.Size>0 ? Sampling.Map(xyuv,grid.Triangles,req.Size) : null },json));
        }
        catch(Exception e) { Console.WriteLine(JsonSerializer.Serialize(new {error=e.ToString()})); }
    }
}

record Request(string Apparel, string Source, string Target, string Body, string Direction,
    string SourceBody=null, string[] Variants=null, string Preferred=null, float Strength=1,
    float Stiffness=0, TuningOverride Tuning=null, RegionFit Region=null, float? Aspect=null, int Size=0);

