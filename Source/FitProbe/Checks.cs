using System.Runtime.CompilerServices;
using System.Reflection;
using RimWorld;
using UniversalApparelCrossFit;
using Verse;

static class Checks
{
    static void Check(bool pass, string detail)
    {
        if (!pass) throw new InvalidDataException(detail);
    }

    // Avoid constructing a live ModContentPack, which would mount content folders.
    private static void CheckContentPacks()
    {
        static ThingDef Def(string name) {
            var def=(ThingDef)RuntimeHelpers.GetUninitializedObject(typeof(ThingDef));
            def.defName=name;
            return def;
        }
        static ModContentPack Pack(string id,bool official) {
            var pack=(ModContentPack)RuntimeHelpers.GetUninitializedObject(typeof(ModContentPack));
            const BindingFlags fields=BindingFlags.Instance|BindingFlags.NonPublic;
            typeof(ModContentPack).GetField("packageIdInt",fields).SetValue(pack,id);
            typeof(ModContentPack).GetField("official",fields).SetValue(pack,official);
            return pack;
        }
        var mod=Def("UnlistedThirdPartyShirt");
        mod.modContentPack=Pack("third.party",false);
        Check(FitRules.NativeOnlyForWearer("Human",mod),"unregistered mod");
        Check(!FitRules.NativeOnlyForWearer("Ratkin",mod),"non-human wearer");
        var human=Def("Human");
        foreach (bool native in new[]{true,false})
        {
            bool allowed=native;
            HarmonyPatches.CanWear_Postfix(mod,human,ref allowed);
            Check(allowed==native,"original HAR result changed");
        }
        var official=Def("Apparel_Duster");
        official.modContentPack=Pack("ludeon.rimworld",false);
        Check(!FitRules.NativeOnlyForWearer("Human",official),"Core classification");
        official.modContentPack=Pack("ludeon.rimworld.royalty",true);
        Check(!FitRules.NativeOnlyForWearer("Human",official),"DLC classification");
        official.modContentPack=mod.modContentPack;
        Check(FitRules.NativeOnlyForWearer("Human",official),"pack must outrank cached owner");
        Check(FitRules.NativeOnlyForWearer("Human",Def("Axolotl_CasualWear")),"missing pack fallback");
        Check(!FitRules.NativeOnlyForWearer("Human",Def("Apparel_Duster")),"Core fallback");
        // Use the game's Wearer lookup and invoke both Harmony paths directly.
        // No loaded map, graphic database, texture access or native rendering is needed.
        static T Empty<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
        var settings=typeof(CrossFitMod).GetProperty(nameof(CrossFitMod.Settings));
        var prior=CrossFitMod.Settings;
        try
        {
            settings.SetValue(null,new CrossFitSettings());
            var pawn=Empty<Pawn>();
            pawn.def=human;
            pawn.story=Empty<Pawn_StoryTracker>();
            pawn.story.bodyType=Empty<BodyTypeDef>();
            pawn.story.bodyType.defName="Fat";
            var tracker=Empty<Pawn_ApparelTracker>();
            tracker.pawn=pawn;
            var item=Empty<Apparel>();
            item.holdingOwner=new ThingOwner<Apparel>(tracker);
            item.def=Def("Axolotl_CasualWear");
            item.def.modContentPack=mod.modContentPack;
            item.def.apparel=Empty<ApparelProperties>();
            item.thingIDNumber=7107;
            Check(ReferenceEquals(item.Wearer,pawn),"fixture wearer");
            var cache=(Dictionary<int,string>)typeof(HarmonyPatches)
                .GetField("ApparelFallbackBodyType",BindingFlags.NonPublic|BindingFlags.Static).GetValue(null);
            cache[item.thingIDNumber]="Thin";
            var body=pawn.story.bodyType;
            ApparelGraphicRecord rec=default;
            bool found=false;
            bool runNative=HarmonyPatches.Patch_TryGetGraphicApparel.Prefix(item,ref body,out bool state,
                false,ref rec,ref found);
            Check(runNative && !state && !found && ReferenceEquals(body,pawn.story.bodyType) &&
                !cache.ContainsKey(item.thingIDNumber),"variant override leaked into native graphics");
            cache[item.thingIDNumber]="Thin";
            HarmonyPatches.Patch_TryGetGraphicApparel.Postfix(item,body,false,ref rec,ref found,state);
            Check(!found && rec.graphic==null && !cache.ContainsKey(item.thingIDNumber),"missing graphic retried");
            var node=Empty<PawnRenderNode_Apparel>();
            node.apparel=item;
            var original=Empty<GraphicMeshSet>();
            var mesh=original;
            cache[item.thingIDNumber]="Thin";
            HarmonyPatches.Patch_ApparelMeshSetFor.Postfix(node,pawn,ref mesh);
            Check(ReferenceEquals(mesh,original) && !cache.ContainsKey(item.thingIDNumber),"native mesh replaced");
        }
        finally { settings.SetValue(null,prior); }
        Console.WriteLine("PASS content pack origin, native HAR verdicts, graphic prefix/postfix, mesh and fallback eviction");
    }

    public static void Run()
    {
        CheckContentPacks();
        var db = ProfileDatabase.Races;
        var human = db["Human"];
        Check(FitRules.NativeOnly("Human","Axolotl"),"HAR to Human must use native rules");
        Check(FitRules.NativeOnly("Human","Human",false),"third party apparel with Human profile");
        Check(FitRules.NativeOnly("Human",null,false),"unprofiled mods in AllLoadedRaces");
        Check(!FitRules.NativeOnly("Human","Human") && !FitRules.NativeOnly("Human",null,true),"Core and DLC");
        Check(!FitRules.NativeOnly("Ratkin","Human") && !FitRules.NativeOnly("Ratkin","Axolotl"),"HAR destinations");
        Check(!FitRules.NativeOnly(null,"Axolotl"),"no known wearer");
        Check(FitRules.Select("Axolotl_CasualWear",db["Axolotl"],"Human","Fat",human.Profiles["Fat"],
            _=>throw new Exception("Unexpected texture lookup"),"Thin")==null,"preference cannot bypass exclusion");
        var dest = db["Alien_Destrier"].Profiles["Hulk"];
        string Pick(Func<string,bool> has) => FitRules.Select("Apparel_Duster",human,"Alien_Destrier","Hulk",dest,has);
        Check(Pick(_=>true)!="Hulk", "large mismatch should switch");
        Check(Pick(x=>x=="Hulk")=="Hulk" && Pick(_=>false)==null, "unavailable artwork");
        Check(FitRules.Select("x",human,"Human","Hulk",dest,_=>true)=="Hulk","native");
        Check(FitRules.Select("x",human,"Alien_Destrier","Hulk",dest,_=>true,"Fat")=="Fat","preference");
        Check(FitRules.Select("x",human,"Alien_Destrier","Hulk",dest,b=>b=="Thin","Fat")=="Thin","missing preference");
        Check(FitRules.Select("x",human,"Alien_Destrier","Child",dest,_=>true)=="Child","child protection");
        // Reproduce the previous hard-pinned bottom edge with the original Hulk sprite forced.
        var hulk=human.Profiles["Hulk"];
        var stress=FitSolver.Build(hulk.South,dest.South,hulk.WaistFrac,dest.WaistFrac,Rot4.South,
            1,1,false,1,0,null,FitRules.For("Apparel_Duster"),"Hulk");
        float last=(stress.Vertices[31].z-stress.Vertices[10].z)/(stress.UV[31].y-stress.UV[10].y);
        Check(last > 0 && last < 2, "stretched last printed row");
        Console.WriteLine($"Forced Hulk to Destrier bottom center stretch {last:F3}");
        foreach(var (key,correction) in FitRules.Current.Targets)
        {
            var parts=key.Split('/');
            var owner=db[ProfileDatabase.ApparelOwner[parts[0]]];
            if (FitRules.NativeOnly(parts[1],owner.DefName)) continue;
            var target=db[parts[1]].Profiles[parts[2]];
            string chosen=FitRules.Select(parts[0],owner,parts[1],parts[2],target,_=>true);
            if (correction.PreferredSourceBodyType!=null) Check(chosen==correction.PreferredSourceBodyType,key);
            foreach(var rot in new[]{Rot4.South,Rot4.East,Rot4.North,Rot4.West})
            {
                var src=owner.Profiles[chosen];
                var tune=ProfileDatabase.ResolveTuning(parts[0],parts[1],parts[2],out _,owner.DefName);
                foreach(float factor in new[]{0f,.5f,1f})
                {
                    var g=FitSolver.Build(src.ForRot(rot),target.ForRot(rot),src.WaistFrac,target.WaistFrac,
                        rot,1,1,rot==Rot4.West,factor,0,tune,FitRules.For(parts[0]),chosen,correction.For(rot));
                    foreach(var uv in g.UV)
                        Check(uv.x>=-1e-6f && uv.x<=1.000001f && uv.y>=-1e-6f && uv.y<=1.000001f,key);
                    for (int t=0;t<g.Triangles.Length;t+=3)
                    {
                        var a=g.Vertices[g.Triangles[t]];
                        var b=g.Vertices[g.Triangles[t+1]];
                        var c=g.Vertices[g.Triangles[t+2]];
                        var ua=g.UV[g.Triangles[t]];
                        var ub=g.UV[g.Triangles[t+1]];
                        var uc=g.UV[g.Triangles[t+2]];
                        float det=(ub.x-ua.x)*(uc.y-ua.y)-(ub.y-ua.y)*(uc.x-ua.x);
                        Check(rot==Rot4.West ? det>0 : det<0,key+" UV fold");
                        Check((b.x-a.x)*(c.z-a.z)-(b.z-a.z)*(c.x-a.x)<0,key+" winding");
                    }
                }
            }
        }
        int frames = 0, faces = 0;
        float min = float.PositiveInfinity, max = 0;
        var bodies = db.Values.SelectMany(r=>r.Profiles.Values).ToArray();
        foreach (var s in bodies)
        foreach (var d in bodies)
        foreach (var r in new[]{Rot4.South,Rot4.East,Rot4.North})
        {
            FitGrid Build(Rot4 rot, float strength, string kind) => FitSolver.Build(
                s.ForRot(rot),d.ForRot(rot),s.WaistFrac,d.WaistFrac,rot,1,1,rot==Rot4.West,
                strength,kind=="armor"?.7f:0,null,new Garment{Kind=kind},"test");
            foreach (string kind in new[]{"shirt","coat","armor"})
            {
                var g=Build(r,1,kind);
                var p=g.Vertices;
                var u=g.UV;
                frames++;
                for (int t=0;t<g.Triangles.Length;t+=3)
                {
                    int i=g.Triangles[t], j=g.Triangles[t+1], k=g.Triangles[t+2];
                    float uv=(u[j].x-u[i].x)*(u[k].y-u[i].y)-(u[j].y-u[i].y)*(u[k].x-u[i].x);
                    float area=(p[j].x-p[i].x)*(p[k].z-p[i].z)-(p[j].z-p[i].z)*(p[k].x-p[i].x);
                    float ratio=area/uv;
                    Check(float.IsFinite(ratio) && ratio>0,"inverted triangle");
                    min=Math.Min(min,ratio); max=Math.Max(max,ratio); faces++;
                }
                if (r==Rot4.East)
                {
                    var west=Build(Rot4.West,1,kind);
                    for (int i=0;i<p.Length;i++)
                        Check(Math.Abs(p[i].x+west.Vertices[i].x)<1e-5f &&
                            Math.Abs(p[i].z-west.Vertices[i].z)<1e-5f,"mirror mismatch");
                }
            }
            var zero=Build(r,0,"shirt");
            for(int i=0;i<zero.UV.Length;i++)
                Check(Math.Abs(zero.Vertices[i].x+.5f-zero.UV[i].x)<1e-5f &&
                    Math.Abs(zero.Vertices[i].z+.5f-zero.UV[i].y)<1e-5f,"zero must be identity");
        }
        Console.WriteLine($"PASS {db.Count} races, {bodies.Length} profiles, {frames} grids, {faces} triangles. Area scale {min:F4}..{max:F4}. Destrier/Hulk uses {Pick(_=>true)}");
    }
}
