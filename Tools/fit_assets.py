"""Index available, complete apparel variants. Only numbers and class names ship."""
from __future__ import annotations

from collections import Counter
import argparse
import json
from pathlib import Path
import re

import numpy as np
from PIL import Image

import audit_block as ab
import preaudit_all42 as pa

ROOT = Path(__file__).resolve().parents[1]
QA = ROOT / 'QA' / 'AgentFit'
RULES = pa.PROFILE_JSON.with_name('fit_rules.json')
DIRECTIONS = ('south','east','north')


def kind_and_cuts(item, db):
    name = item['defName'] + '/' + item['path']
    # Filename hints distinguish suspension points. Verify continuity on each actual variant.
    kind = 'shirt'
    for category, pattern in [('cape',r'cape|cloak|mantle|poncho'),
                              ('armor',r'armor|armour|cuirass|carapace|exosuit|plate'),
                              ('dress',r'dress|robe|gown|skirt|kimono|yukata|hanfu'),
                              ('coat',r'coat|duster|parka|trench|jacket')]:
        if re.search(pattern, name, re.I):
            kind = category
            break
    cuts = {}
    flared = []
    for bt, paths in item['variants'].items():
        sil = db['races'][item['srcRace']]['profiles'][bt]
        gaps = []
        for d in DIRECTIONS:
            with Image.open(paths[d]) as image:
                a = np.asarray(image.convert('RGBA'))[:,:,3]
            h, w = a.shape
            s = sil[d]
            top, bottom = s['yTop'], s['yBot']
            rows = np.any(a>8,axis=1)
            # No clipping through connected artwork. Only allow a cut between a
            # major upper piece and separate footwear below the pelvis.
            lo, hi = int((bottom-.06*(bottom-top))*h), int((bottom+.085)*h)
            gap = np.flatnonzero(~rows[lo:hi]) + lo
            if 'yFoot' in s and len(gap) and rows[:lo].sum() > .18*h:
                blocks = np.split(gap, np.where(np.diff(gap)!=1)[0]+1)
                span = max(blocks,key=len)
                cut = int(np.median(span))
                if len(span)>=max(3,.016*h) and rows[cut:].sum()>.035*h:
                    gaps.append(round((cut+.5)/h,5))
            if d=='south':
                def width(f0,f1):
                    band=a[int((top+f0*(bottom-top))*h):int((top+f1*(bottom-top))*h)]>40
                    if not len(band): return 0
                    widths=np.where(band.any(1),w-np.argmax(band,1)-np.argmax(band[:,::-1],1),0)
                    return float(np.median(widths))/w
                upper=width(.19,.41)
                lower=width(.85,1.02)
                flared.append(lower>max(upper*1.28,2.42*max(s['hw'])) and upper>.06)
        if len(gaps)==3:
            cuts[bt]=gaps
    if kind=='shirt' and flared and all(flared):
        kind='dress'
    entry={'kind':kind}
    if item.get('shared'): entry['sharedSource']=next(iter(item['variants']))
    if cuts: entry['cuts']=cuts
    return entry


def scan(save_rules=False):
    QA.mkdir(parents=True,exist_ok=True)
    db=json.loads(pa.PROFILE_JSON.read_text('utf8'))
    packages=ab.build_pkg_dir_map()
    races=list(db['races'])
    bodies=ab.resolve_branch_body_pngs(db,packages,races)
    assets=ab.resolve_apparel_defs_with_textures(db,packages,races,all_variants=True)
    items={x['defName']:x for x in assets}
    missing=sorted(set(db['apparelOwner'])-set(db['skipDeform'])-set(items))
    data={'bodies':{r+'/'+b:m for (r,b),m in bodies.items()},'apparel':items,'unresolved':missing}
    (QA/'assets.json').write_text(json.dumps(data,default=str,ensure_ascii=False,indent=1),'utf8')
    print('resolved',len(bodies),'body branches,',len(items),'apparel,',
          sum(len(a['variants']) for a in items.values()),'variants. Unresolved:',len(missing))
    if save_rules:
        rules=json.loads(RULES.read_text('utf8')) if RULES.exists() else {'schemaVersion':1,'targets':{}}
        catalog={k:kind_and_cuts(v,db) for k,v in items.items()}
        print(Counter(x['kind'] for x in catalog.values()), 'detached:', sum('cuts' in x for x in catalog.values()))
        rules['garments']={k:v for k,v in sorted(catalog.items()) if v!={'kind':'shirt'}}
        out=QA/'catalog.json'
        out.write_text(json.dumps(rules,ensure_ascii=False,indent=2)+'\n','utf8')
        print(out)


if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('--catalog',action='store_true')
    scan(parser.parse_args().catalog)
