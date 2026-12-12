"""Offline Agent search. Only writes QA proposals. Never modifies live settings or shipped JSON."""
from __future__ import annotations

import argparse
from functools import lru_cache
import json
import math
from pathlib import Path

import cv2
import numpy as np
from PIL import Image

import audit_block as ab
import fit_engine as engine
from fit_assets import QA, RULES, DIRECTIONS, scan
from preaudit_all42 import PROFILE_JSON

# These explicit pairs span silhouette families across the supported transfer directions.
PILOT = [
    ('Apparel_Duster','Alien_Destrier','Hulk'),
    ('Apparel_BasicShirt','NivarianRace_Pawn','Hulk'),
    ('Apparel_Parka','Mugirl','Female'),
    ('Apparel_NivarianDailyCoat','Alien_Destrier','Hulk'),
    ('Axolotl_CasualWear','Mugirl','Female'),
    ('RK_ChefSuit','Axolotl','Thin'),
    ('Epona_Apparel_WovenCottonSuit','Ratkin','Thin'),
    ('Mincho_Knitwear','NivarianRace_Pawn','Female'),
    ('Mugirl_MilitaryUniform','NivarianRace_Pawn','Thin'),
    ('Apparel_Duster','Mincho_ThingDef','Mincho_Body_Large_Mintchoco_Slime'),
    ('Apparel_NivarianFloralDress','Axolotl','Thin'),
    ('Apparel_BasicShirt','Ratkin','Thin'),
]
SIZE=160


@lru_cache(maxsize=48)
def opened(path):
    with Image.open(path) as im:
        return im.convert('RGBA')


def semantic_band(im, sil):
    """Corresponding locations on torso only. Ignore tails, slime puddles and margins."""
    t=np.linspace(.1,.91,64)
    ys=sil['yTop']+t*(sil['yBot']-sil['yTop'])
    knots=np.linspace(0,1,len(sil['hw']))
    center=np.interp(t,knots,sil['cx'])
    half=np.interp(t,knots,sil['hw'])
    xs=center[:,None]+half[:,None]*np.linspace(-.98,.98,64)
    a=np.asarray(im)[:,:,3]
    return cv2.remap(a,(xs*a.shape[1]-.5).astype('f'),
                     (np.broadcast_to(ys[:,None],xs.shape)*a.shape[0]-.5).astype('f'),
                     cv2.INTER_LINEAR)>80


def coverage(native, fitted, source, target):
    a=semantic_band(native,source).astype('uint8')
    b=semantic_band(fitted,target)
    # Tolerate antialiasing and small offsets. Compare *where* skin was meant to
    # show, not just how much. Closing a lapel is a regression even at 100% coverage.
    kernel=np.ones((3,3),'uint8')
    lost=(cv2.erode(a,kernel)>0)&~b
    filled=(cv2.dilate(a,kernel)==0)&b
    return float(lost.mean()),float(filled.mean())


def distortion(mesh,raw,*,include_mean=False):
    """Singular-value ratio in source-quad units. Uniform resizing is free.
    Weight the bulk penalty by original visible area, not vertex density.
    """
    tri=mesh['xyuv'][mesh['indices']].astype('d')
    a,b,c=tri.transpose(1,0,2)
    e,f=b-a,c-a
    det=e[:,2]*f[:,3]-e[:,3]*f[:,2]
    jx=(e[:,:2]*f[:,3,None]-f[:,:2]*e[:,3,None])/det[:,None]
    jy=(f[:,:2]*e[:,2,None]-e[:,:2]*f[:,2,None])/det[:,None]
    jac=np.abs(jx[:,0]*jy[:,1]-jx[:,1]*jy[:,0])
    k=(jx**2+jy**2).sum(1)/(2*jac)
    cond=k+np.sqrt(np.maximum(0,k*k-1))
    alpha=np.asarray(raw)[:,:,3]
    uv=(a[:,2:]+b[:,2:]+c[:,2:])/3
    opacity=alpha[(uv[:,1]*raw.height).astype(int),(uv[:,0]*raw.width).astype(int)]
    visible=opacity>24
    if not visible.any():
        raise ValueError('No visible source triangles')
    ratios=cond[visible]
    if not np.isfinite(ratios).all(): raise ValueError('Degenerate visible triangle')
    stats=(float(np.quantile(ratios,.95)),float(ratios.max()))
    if not include_mean: return stats
    weight=np.abs(det[visible])*opacity[visible]
    return (*stats, float(np.average(np.log(ratios),weights=weight)))


def preserves_print(metrics,base):
    # No gradual drift through many small improvements to coverage.
    return (metrics['p95'] <= base['p95']*1.06
            and metrics['peak'] <= max(2.5,base['peak']*1.08)
            and metrics['meanLogStretch'] <= base['meanLogStretch']+.035)


def evaluate(item,race,bt,db,direction,region=None,forced=None):
    name=item['defName']
    owner=item['srcRace']
    mesh=engine.solve(apparel=name,source=owner,variants=list(item['variants']),preferred=forced,
                      target=race,body=bt,direction=direction,region=region,size=SIZE)
    source_bt=mesh['bt']
    raw=opened(item['variants'][source_bt][direction])
    src=db[owner]['profiles'][source_bt][direction]
    dst=db[race]['profiles'][bt][direction]
    fitted=engine.sample(raw,mesh)
    loss,closed=coverage(raw,fitted,src,dst)
    p95,peak,mean_log=distortion(mesh,raw,include_mean=True)
    score=loss*130+closed*80+mean_log*5+math.log(p95)*2.4+max(0,peak-2.5)*.4
    return {'source':source_bt,'lost':round(loss,5),'closed':round(closed,5),
            'p95':round(p95,3),'peak':round(peak,3),'meanLogStretch':round(mean_log,5),'score':round(score,4)}


def search(item,race,bt,db,rules):
    key='/'.join([item['defName'],race,bt])
    old=rules['targets'].get(key,{})
    baseline={d:evaluate(item,race,bt,db,d) for d in DIRECTIONS}
    chosen=baseline['south']['source']
    def total(metrics):
        return sum(m['score'] for m in metrics.values())
    best=baseline
    for variant in item['variants']:
        if variant==chosen: continue
        trial={d:evaluate(item,race,bt,db,d,forced=variant) for d in DIRECTIONS}
        if (total(trial)+1.2 < total(best)
                and all(preserves_print(trial[d],baseline[d]) and
                        trial[d]['lost']<=baseline[d]['lost']+.01 and
                        trial[d]['closed']<=baseline[d]['closed']+.01 for d in DIRECTIONS)):
            chosen=variant
            best=trial
    changes=dict(old)
    if chosen!=baseline['south']['source']:
        changes['preferredSourceBodyType']=chosen
    results={}
    for d in DIRECTIONS:
        params=dict(old.get(d,{}))
        winner=best[d]
        # Bounded coordinate descent, penalize changes to printed details and loose hems.
        options={'shoulderWidth':(.94,1.08,1.16),'chestWidth':(.94,1.08,1.18),
                 'waistWidth':(.94,1.08,1.16),'hipWidth':(.96,1.10),'hemWidth':(.96,1.1),
                 'neckWidth':(.9,1.1),'neckOffset':(-.025,-.012,.012),'hemLength':(.94,1.06),
                 'anchorDelta':(-.035,.035),'regionStiffness':(.5,1.7)}
        if d=='east': options.update(frontDepth=(.96,1.1,1.2),backDepth=(.96,1.10))
        if winner['score']>.85:
            for field,values in options.items():
                ref=params
                for value in values:
                    trial={**ref,field:value}
                    metrics=evaluate(item,race,bt,db,d,trial,chosen)
                    if (metrics['score']+.24 < winner['score'] and metrics['lost'] <= winner['lost']+.003
                            and metrics['closed']<=winner['closed']+.004
                            and preserves_print(metrics,baseline[d])):
                        winner,params=metrics,trial
        if params: changes[d]=params
        results[d]=winner
    return {'key':key,'before':baseline,'after':results,
            'proposal':changes if total(results)+.35<total(baseline) else None,
            'needsReview':True}


def main():
    ap=argparse.ArgumentParser()
    ap.add_argument('--block',type=int,choices=ab.BLOCKS)
    ap.add_argument('--defs',help='Comma-separated defs')
    ap.add_argument('--targets',help='Comma-separated Race/BodyType pairs or all')
    ap.add_argument('--auto-flagged',action='store_true')
    ap.add_argument('--tag',default='pilot')
    args=ap.parse_args()
    if not (QA/'assets.json').exists(): scan()
    data=json.loads((QA/'assets.json').read_text('utf8'))
    db=json.loads(PROFILE_JSON.read_text('utf8'))['races']
    rules=json.loads(RULES.read_text('utf8'))
    jobs=PILOT
    if args.defs or args.block or args.targets:
        selected=set(args.defs.split(',')) if args.defs else set(data['apparel'])
        if args.auto_flagged:
            if not args.block: ap.error('--auto-flagged requires --block with an audit manifest')
            manifest=QA.parent/'AllHAR'/'FullApparel'/f'Block{args.block}'/'manifest.json'
            selected &= {x['defName'] for x in json.loads(manifest.read_text('utf8'))
                         if max(x['clip_s'],x['clip_e'])>6.5 or abs(x['cx_err'])>.032}
        jobs=[]
        for name in sorted(selected):
            if name not in data['apparel']:
                print('Missing complete variant:',name)
                continue
            sr=data['apparel'][name]['srcRace']
            if args.block and sr not in ab.BLOCKS[args.block]: continue
            targets=list(data['bodies']) if args.targets=='all' else (
                args.targets or '/'.join(engine.reference_target(sr))).split(',')
            jobs.extend((name,*target.split('/')) for target in targets if target.split('/')[0]!=sr)
    report={'assembly':None,'rules':engine.digest(RULES),'profiles':engine.digest(PROFILE_JSON),
            'tuning':engine.digest(RULES.with_name('tuning_overrides.json')),'cases':[]}
    for name,race,bt in jobs:
        if engine.native_only(data['apparel'][name]['srcRace'],race):
            print('Native graphics, skipped:', name, race, bt)
            continue
        try:
            result=search(data['apparel'][name],race,bt,db,rules)
        except ValueError as ex:
            result={'key':f'{name}/{race}/{bt}','error':str(ex),'needsReview':True}
        report['cases'].append(result)
        print(result['key'], result.get('error') or result.get('proposal') or 'baseline',flush=True)
    if report['cases']: report['assembly']=engine.digest(engine.PROBE.with_name(engine.MOD))
    path=QA/f'{args.tag}.json'
    path.write_text(json.dumps(report,indent=2)+'\n','utf8')
    print(path)


if __name__=='__main__': main()
