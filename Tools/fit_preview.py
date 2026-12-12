"""RimPreview replay of the actual mod vertex/index/UV packets with original PNGs."""
from __future__ import annotations
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import sys

import fit_engine as engine
from fit_assets import QA, ROOT, RULES

PREVIEW=ROOT.parent/'rimdevtools'/'rimpreview'/'rimpreview.py'
SHADERS=ROOT/'Tools'/'Preview'
INPUTS=[RULES,RULES.with_name('race_profiles.json'),RULES.with_name('tuning_overrides.json'),
        engine.PROBE.with_name(engine.MOD),Path(__file__),ROOT/'Tools'/'fit_engine.py']


def make_scene(batch, assets, final, width=1200):
    roots={}
    files={}
    textures={}
    meshes={}
    passes={'clear':dict(op='clear',target='screen',color=[.18,.21,.25,1])}
    frames=[]
    handles={}

    def pin(path):
        path=Path(path).resolve()
        if path not in handles:
            root=next((p for p in path.parents if p.name.lower() in ('294100','rimmod','mods')),path.parent)
            r='root'+str(list(roots.values()).index(str(root)) if str(root) in roots.values() else len(roots))
            roots[r]=str(root)
            name='file'+str(len(files))
            files[name]=dict(root=r,path=path.relative_to(root).as_posix(),sha256=engine.digest(path))
            handles[path]=name
        return handles[path]

    program=dict(vertex=pin(SHADERS/'fit.vert'),fragment=pin(SHADERS/'fit.frag'))
    for name,flip in [('plain',False),('mirror',True)]:
        values=[[float(1-x if flip else x),y,x,y] for x,y in [(0,0),(1,0),(1,1),(0,1)]]
        meshes[name]=dict(mode='triangles',indices=[0,1,2,0,2,3],attributes={'xyuv':dict(components=4,values=values)})

    for frame,d in enumerate(('south','east','north','west')):
        run=['clear']
        art='east' if d=='west' else d
        plain='mirror' if d=='west' else 'plain'
        def draw(path,mesh,x,y):
            tex=pin(path)
            textures[tex]=dict(file=tex,origin='top-left',filter='linear',wrap='clamp')
            key='p'+str(len(passes))
            passes[key]=dict(op='draw',target='screen',program='fit',mesh=mesh,blend='alpha',
                             depthTest='off',depthWrite=False,cull='none',samplers={'sprite':dict(texture=tex)},
                             uniforms={'placement':[(x-1)*2/3,1-(2*y+1)/len(batch),.62,-2.2/len(batch)]})
            run.append(key)

        for y,case in enumerate(batch):
            name,race,bt=case['key'].split('/')
            item=assets['apparel'][name]
            owner=item['srcRace']
            correction=case.get('proposal') or {}
            extra={} if final else {'region':correction.get(art),'preferred':correction.get('preferredSourceBodyType')}
            base=dict(apparel=name,source=owner,target=race,body=bt,direction=d,variants=list(item['variants']),
                      stiffness=case.get('stiffness',0))
            fitted=engine.solve(**base,**extra)
            src=fitted['bt']
            draw(assets['bodies'][owner+'/'+src][art],plain,0,y)
            under=case.get('under')
            if under:
                inner=assets['apparel'][under]
                draw(inner['variants'][src][art],plain,0,y)
            draw(item['variants'][src][art],plain,0,y)
            # Middle is the automatic fit without item deltas. Right is proposed or shipped.
            for col,grid in [(1,engine.solve(**base,region={},preferred='')), (2,fitted)]:
                draw(assets['bodies'][race+'/'+bt][art],plain,col,y)
                layers=[]
                if under:
                    inside=dict(apparel=under,source=inner['srcRace'],target=race,body=bt,direction=d,
                                variants=list(inner['variants']))
                    if col==1: inside.update(region={},preferred='')
                    layers.append((inner,engine.solve(**inside)))
                layers.append((item,grid))
                for piece,packet in layers:
                    mesh='m'+str(len(meshes))
                    meshes[mesh]=dict(mode='triangles',indices=packet['indices'].ravel().tolist(),
                        attributes={'xyuv':dict(components=4,values=packet['xyuv'].astype(float).round(7).tolist())})
                    draw(piece['variants'][packet['bt']][art],mesh,col,y)
        frames.append(dict(tick=frame*20,run=run))
    return dict(schemaVersion=1,provider='waylith-shader-pipeline',fps=3,title='Apparel fit geometry',
        scene=dict(width=width,height=round(width*.282)*len(batch),tickRate=60,assetRoots=roots,files=files,
            programs={'fit':program},meshes=meshes,textures=textures,passes=passes,frames=frames,output='screen',
            targets={'screen':dict(format='rgba8',depth=False)},
            scope='Normalized torso UVs. Columns: native, automatic, reviewed candidate. Rows: '+
                  ' | '.join(x['key'] for x in batch)+
                  '. Inner layers: '+str([x.get('under') for x in batch])+
                  '. Unlit alpha replay, no head, shader masks, lighting, HAR offsets or engine hooks.'))


def main():
    parser=argparse.ArgumentParser()
    parser.add_argument('report',type=Path)
    parser.add_argument('folder',type=Path)
    parser.add_argument('--final',action='store_true')
    parser.add_argument('--width',type=int,default=1200)
    args=parser.parse_args()
    assets=json.loads((QA/'assets.json').read_text('utf8'))
    report=json.loads(args.report.read_text('utf8'))
    cases=[]
    for case in report['cases']:
        name,race,_=case['key'].split('/')
        pieces=[name]+([case['under']] if case.get('under') else [])
        if any(engine.native_only(assets['apparel'][piece]['srcRace'],race) for piece in pieces):
            print('Native graphics, skipped:',case['key'])
            continue
        cases.append(case)
    if not cases:
        print('No eligible cases to preview.')
        return
    out=args.folder.resolve()
    out.mkdir(parents=True,exist_ok=False)
    for i in range(0,len(cases),2):
        scene=make_scene(cases[i:i+2],assets,args.final,args.width)
        if not args.final and (report['assembly']!=engine.digest(INPUTS[3]) or
            report['rules']!=engine.digest(RULES) or report['profiles']!=engine.digest(INPUTS[1]) or
            report['tuning']!=engine.digest(INPUTS[2])):
            raise ValueError('Candidate changed, rerun agent search')
        page=out/('page'+str(i//2+1))
        manifest=page.with_suffix('.json')
        manifest.write_text(json.dumps(scene,separators=(',',':')),'utf8')
        subject='fit-'+hashlib.sha256(''.join(engine.digest(p) for p in INPUTS).encode()).hexdigest()[:24]
        common=[str(page),'--scene',str(manifest)]
        for path in INPUTS: common+=['--input',str(path)]
        cmd=[sys.executable,'-B',str(PREVIEW)]
        subprocess.run(cmd+['render',str(manifest),'--subject',subject,'--out',str(page),'--tick','20']+
                       common[3:],check=True)
        info=subprocess.check_output(cmd+['inspect']+common,encoding='utf8')
        (out/(page.name+'-inspect.json')).write_text(info,'utf8')
        print(page,subject,flush=True)


if __name__=='__main__': main()
