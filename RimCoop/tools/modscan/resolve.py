# usage: python3 -I resolve.py IDS.txt MODS_DIR [MODS_DIR...] > mods.tsv
# One line per found mod: id, packageId, name, 1.7 support, assemblies it loads in RimWorld 1.7
import os,re,sys,xml.etree.ElementTree as ET
ids=open(sys.argv[1]).read().split()
roots=sys.argv[2:]
def folder(i): return next((os.path.join(r,i) for r in roots if os.path.isfile(os.path.join(r,i,'About','About.xml'))),None)
def meta(d):
    r=ET.parse(os.path.join(d,'About','About.xml')).getroot()
    return ((r.findtext('packageId') or '').strip(), (r.findtext('name') or '').strip(), [li.text.strip() for li in r.findall('supportedVersions/li')])
active=set()
have=[i for i in ids if folder(i)]
for i in ids:
    if i not in have: print('нет на диске:',i,file=sys.stderr)
metas={i:meta(folder(i)) for i in have}
active={m[0].lower() for m in metas.values()}|{'brrainz.harmony','ludeon.rimworld','ludeon.rimworld.royalty','ludeon.rimworld.ideology','ludeon.rimworld.biotech','ludeon.rimworld.anomaly','ludeon.rimworld.odyssey'}
def ver(s):
    return tuple(int(x) for x in s.lstrip('v').split('.'))
def folders(d):
    lf=os.path.join(d,'LoadFolders.xml')
    if not os.path.isfile(lf):
        c=[f for f in os.listdir(d) if re.fullmatch(r'1\.\d',f) and ver(f)<=(1,7)]
        out=[max(c,key=ver)] if c else []
        return out+(['Common'] if os.path.isdir(d+'/Common') else [])+['']
    r=ET.parse(lf).getroot()
    blocks={e.tag.lstrip('v'):e for e in r}
    c=[k for k in blocks if re.fullmatch(r'1\.\d',k) and ver(k)<=(1,7)]
    b=blocks[max(c,key=ver)] if c else blocks.get('default')
    out=[]
    for li in b:
        am=li.get('IfModActive'); nm=li.get('IfModNotActive')
        if am and not any(x.strip().lower() in active for x in am.split(',')): continue
        if nm and any(x.strip().lower() in active for x in nm.split(',')): continue
        t=(li.text or '').strip().strip('/'); out.append(t)
    # the game gives the folder listed last the highest priority
    return out[::-1]
SKIP=re.compile(r'^(0harmony|0multiplayerapi|harmonylib|system\.|0prepatcherapi|newtonsoft)',re.I)
for i in have:
    d=folder(i); seen={}
    for f in folders(d):
        a=os.path.join(d,f,'Assemblies') if f else os.path.join(d,'Assemblies')
        if os.path.isdir(a):
            # as in the game, subfolders of Assemblies load too
            for top,dirs,names in os.walk(a):
                dirs.sort()
                for x in sorted(names):
                    if x.lower().endswith('.dll') and not SKIP.match(x): seen.setdefault(x,os.path.join(top,x))
    pid,name,sv=metas[i]
    print('\t'.join([i,pid,name,'1.7' if '1.7' in sv else 'max '+(sv[-1] if sv else '?'),';'.join(seen.values())]))
