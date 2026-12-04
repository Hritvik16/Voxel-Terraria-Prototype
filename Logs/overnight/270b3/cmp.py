import sys,re
def scenes(f):
    d={};n=None
    for l in open(f):
        if l.startswith('== '): n=l.split()[1].rstrip(':'); d[n]=[]
        else: d[n].append(l.rstrip())
    return d
fs=[scenes(f) for f in sys.argv[1:]]
for n in fs[0]:
    bodies=[[l for l in f[n] if not l.startswith(('#','marks'))] for f in fs]
    print('==',n,'IDENTICAL' if all(b==bodies[0] for b in bodies) else 'differ')
    for f,name in zip(fs,sys.argv[1:]):
        for l in f[n]:
            if l.startswith(('END','marks','layers')) and not (l.startswith('layers') and not n.startswith('settle')): print('  ',name.split('_')[-1][:-4].ljust(6),re.sub(r' (0,)+',' ..',l)[:230])
