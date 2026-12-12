using System.Text.Json;
using UniversalApparelCrossFit;
using Verse;

static class CatalogChecks
{
    public static void Run(string root)
    {
        string path=Path.Combine(root,"QA","AgentFit","assets.json");
        using var doc=JsonDocument.Parse(File.ReadAllText(path));
        var db=ProfileDatabase.Races;
        int cases=0,grids=0,faces=0,items=0,switched=0,nativeOnly=0,officialToAlien=0,alienToAlien=0;
        foreach(var app in doc.RootElement.GetProperty("apparel").EnumerateObject())
        {
            string def=app.Name;
            string ownerName=app.Value.GetProperty("srcRace").GetString();
            if (ProfileDatabase.SkipDeformApparel.Contains(def) || ProfileDatabase.ApparelOwner[def]!=ownerName)
                throw new InvalidDataException("Stale apparel index: "+def);
            var source=db[ownerName];
            var variants=app.Value.GetProperty("variants").EnumerateObject().Select(x=>x.Name).ToHashSet();
            var garment=FitRules.For(def);
            items++;
            foreach(var dst in db.Values)
            {
                if (dst.DefName==ownerName) continue;
                foreach (var (body,ds) in dst.Profiles)
                {
                    if (FitRules.NativeOnly(dst.DefName,ownerName))
                    {
                        if (dst.DefName!="Human" || ownerName=="Human" ||
                            FitRules.Select(def,source,dst.DefName,body,ds,variants.Contains)!=null)
                            throw new InvalidDataException("Incorrect native routing: "+def);
                        nativeOnly++;
                        continue;
                    }
                    if (dst.DefName=="Human") throw new InvalidDataException("Mod apparel routed to Human");
                    if (ownerName=="Human") officialToAlien++; else alienToAlien++;
                    string bt=FitRules.Select(def,source,dst.DefName,body,ds,variants.Contains);
                    if (bt==null || !variants.Contains(bt)) throw new InvalidDataException(def+" variant");
                    if (body!=bt && variants.Contains(body)) switched++;
                    var ss=source.Profiles[bt];
                    var fit=FitRules.Override(def,dst.DefName,body);
                    var tune=ProfileDatabase.ResolveTuning(def,dst.DefName,body,out _,ownerName);
                    cases++;
                    foreach (var rot in new[]{Rot4.South,Rot4.East,Rot4.North,Rot4.West})
                    {
                        // Geometry stress test, not a simulation of the game's material stats.
                        var g=FitSolver.Build(ss.ForRot(rot),ds.ForRot(rot),ss.WaistFrac,ds.WaistFrac,rot,
                            dst.DrawScaleX,dst.DrawScaleZ,rot==Rot4.West,1,garment.Kind=="armor"?.58f:0,
                            tune,garment,bt,fit?.For(rot));
                        grids++;
                        for (int t=0;t<g.Triangles.Length;t+=3)
                        {
                            int i=g.Triangles[t],j=g.Triangles[t+1],k=g.Triangles[t+2];
                            var a=g.Vertices[i]; var b=g.Vertices[j]; var c=g.Vertices[k];
                            var u=g.UV[i]; var v=g.UV[j]; var w=g.UV[k];
                            float det=(b.x-a.x)*(c.z-a.z)-(b.z-a.z)*(c.x-a.x);
                            float uv=(v.x-u.x)*(w.y-u.y)-(v.y-u.y)*(w.x-u.x);
                            if (!(det < 0 && float.IsFinite(det) && (rot==Rot4.West ? uv>0 : uv<0)))
                                throw new InvalidDataException($"{def}/{bt} -> {dst.DefName}/{body} {rot.AsInt} face {t/3}");
                            faces++;
                        }
                    }
                }
            }
        }
        if (nativeOnly==0 || officialToAlien==0 || alienToAlien==0)
            throw new InvalidDataException("Missing direction coverage");
        Console.WriteLine($"Native-only {nativeOnly}, Core/DLC to HAR {officialToAlien}, HAR to HAR {alienToAlien}.");
        Console.WriteLine($"PASS {items} garments, {cases} cross-race pairs, {switched} changed despite same name, {grids} directional meshes, {faces} triangle/UV checks.");
    }
}
