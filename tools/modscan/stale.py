import re,collections
types={}
cur=None
for l in open('types.txt',errors='replace'):
    if l.startswith('TYPE '):
        n,_,b=l[5:].rstrip('\n').partition(' : '); cur=n.lstrip('.').replace('/','+'); types[cur]=[set(),b.lstrip('.').replace('/','+')]
    elif cur: types[cur][0].add(l.strip())
for l in open('fields.txt',errors='replace'):
    m=re.match(r'\.?(\S+?)::(\S+) : ',l)
    if m and m.group(1).replace('/','+') in types: types[m.group(1).replace('/','+')][0].add(m.group(2))
roots={t.split('.')[0] for t in types if '.' in t}
def has(t,m):
    while t in types:
        s=types[t][0]
        if m in s or 'get_'+m in s or '<'+m+'>k__BackingField' in s: return True
        b=types[t][1]
        if b not in types: return None if b.startswith(('Verse','RimWorld')) else False
        t=b
    return False
mod=None; out=collections.defaultdict(set); total=collections.Counter()
for l in open('mpc_il.txt',errors='replace'):
    if l.startswith('== '):
        mod=l[3:].split('::')[0].lstrip('.').split('/')[0].replace('Multiplayer.Compat.',''); continue
    m=re.search(r'ldstr "([A-Za-z_][\w\.\+/]*)(?::([\w<>\|]+))?"',l)
    if not m or not mod or not mod.startswith('Vanilla') and mod not in ('VEE','VehicleFramework'): continue
    t,member=m.group(1).replace('/','+'),m.group(2)
    if '.' not in t or t.split('.')[0] not in roots: continue
    total[mod]+=1
    if t not in types: out[mod].add('тип '+t)
    elif member and member!='.ctor' and has(t,member) is False: out[mod].add(t+':'+member)
for k in sorted(out): print(k,len(out[k]),'из',total[k],'|',' ; '.join(sorted(out[k])[:7]))
print('модулей проверено',len(total),'ссылок',sum(total.values()),'пропавших',sum(map(len,out.values())))
