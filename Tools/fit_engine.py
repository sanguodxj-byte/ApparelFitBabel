"""Use the compiled mod's actual solver. Python only samples its UVs for QA."""
from __future__ import annotations

import atexit
import base64
import hashlib
import json
import os
from pathlib import Path
import subprocess

import cv2
import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
GAME = Path(os.environ.get('RIMWORLD_PATH', r'D:\Steam\steamapps\common\RimWorld'))
PROBE = ROOT/'Source/FitProbe/bin/Release/net10.0/FitProbe.dll'
MOD = 'UniversalApparelCrossFit.dll'
_worker = None


def native_only(source, target):
    """The offline index groups Core and all official DLC under Human."""
    return target.casefold() == 'human' and source.casefold() != 'human'


def reference_target(source):
    """Fixed reference for audit sheets, always a different race."""
    return ('Ratkin', 'Thin') if source == 'Axolotl' else ('Axolotl', 'Thin')


def digest(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


def build():
    candidate = ROOT/'QA/FitBuild'
    for project, setting in [('UniversalApparelCrossFit',f'-p:OutputPath={candidate}'),
                             ('FitProbe', f'-p:Candidate={candidate/MOD}')]:
        subprocess.run(['dotnet','build',str(ROOT/'Source'/project),'-c','Release','--nologo',
                        f'-p:RimWorldPath={GAME}',setting],check=True)
    if digest(PROBE.with_name(MOD)) != digest(candidate/MOD):
        raise RuntimeError('Probe loaded the wrong assembly')


def close():
    global _worker
    if _worker:
        _worker.stdin.close()
        _worker.wait(timeout=10)
        _worker.stdout.close()
        _worker = None


atexit.register(close)


def solve(**kw):
    global _worker
    if _worker is None:
        build()
        _worker = subprocess.Popen(['dotnet',str(PROBE),str(ROOT),str(GAME)],
                                   stdin=subprocess.PIPE,stdout=subprocess.PIPE,
                                   text=True,encoding='utf8')
    _worker.stdin.write(json.dumps(kw,allow_nan=False)+'\n')
    _worker.stdin.flush()
    line = _worker.stdout.readline()
    if not line:
        raise RuntimeError(f'FitProbe stopped: {_worker.poll()}')
    data=json.loads(line)
    if 'error' in data:
        raise RuntimeError(data['error'])
    data['xyuv']=np.asarray(data['xyuv'],np.float32).reshape(-1,4)
    data['indices']=np.asarray(data['indices'],np.int32).reshape(-1,3)
    if data['map']:
        data['map']=np.frombuffer(base64.b64decode(data['map']),'<f4').reshape(kw['size'],kw['size'],2)
    return data


def sample(src, mesh):
    rgba=np.asarray(src.convert('RGBA'))
    lookup=mesh['map']
    xy=lookup*np.array([rgba.shape[1],rgba.shape[0]],np.float32)-.5
    result=cv2.remap(rgba,xy,None,cv2.INTER_LINEAR,borderMode=cv2.BORDER_REPLICATE)
    result[lookup[:,:,0]<0]=0
    return Image.fromarray(result)


def request(name, source, source_bt, target, body, direction, **kw):
    return dict(apparel=name,source=source,sourceBody=source_bt,target=target,
                body=body,direction=direction,**kw)

