import pickle
d=open('/home/claude/data/flash.bin','rb').read()
out=pickle.load(open('/home/claude/hunt/ldx.pkl','rb'))
R={0x10030:'2D',0x10038:'3D',0x10034:'2Dw?',0x228e2:'f228e2'}
def scan(i):
    # from i (after LDX 4 bytes) scan up to 24 bytes for fa 01 00 3x / fa 02 28 e2
    s=[]
    j=i+4
    while j<i+30:
        if d[j]==0xfa:
            t=(d[j+1]<<16)|(d[j+2]<<8)|d[j+3]
            return R.get(t,f'jsr{t:05x}'),d[i+4:j].hex(' ')
        j+=1
    return '?',d[i+4:i+16].hex(' ')
for i,v,pre,post in sorted(out):
    k,between=scan(i)
    print(f"{i:05x} {v:04x} {k:5} pre[{d[i-8:i].hex(' ')}] mid[{between}]")
