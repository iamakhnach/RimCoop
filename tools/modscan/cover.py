# which candidates does Multiplayer Compatibility mention (string literal, or typed reference)
import re
txt=open('mpc_il.txt',errors='replace').read()
lits=set(re.findall(r'ldstr "(.*?)"',txt))
refs=set(re.findall(r' (\S+::\S+)',txt))
def covered(full):
    t,m=full.split('::',1)
    short=t.split('.')[-1]
    exact=[s for s in lits if s in (t+':'+m, t+'.'+m, short+':'+m)] + [r for r in refs if r==full]
    if exact: return 'метод'
    if any(s==t or s.startswith(t+':') or s.startswith(t+'+') for s in lits) or any(r.startswith(t+'::') for r in refs): return 'тип'
    return 'НЕТ'
for l in open('scan.tsv'):
    mod,kind,where,what=l.rstrip('\n').split('\t')
    if kind in ('VIEW_GATED_RAND','DRAW_RAND','SIM_NONDET'): print(kind,covered(where),where,sep=' | ')
    elif kind=='SIM_VIEW' and 'ShouldSpawnMotesAt' not in what: print(kind,covered(where),where,what.split('  <=')[0],sep=' | ')
    elif kind in ('GIZMO_CUSTOM','COMMAND_OWN'): 
        t=where; print(kind, 'тип' if any(s.startswith(t) for s in lits) or any(r.startswith(t+'::') for r in refs) else 'НЕТ', t, sep=' | ')
