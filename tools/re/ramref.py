import sys
d=open('/home/claude/data/flash.bin','rb').read()
for a in sys.argv[1:]:
    v=int(a,16); p=v.to_bytes(2,'big')
    hits=[]; i=d.find(p)
    while i!=-1:
        if not (0x2000<=i<0x42ab) and i>=2: hits.append(f"{i-2:05x}:{d[i-2:i].hex()}")
        i=d.find(p,i+1)
    # filter to those with 17/27/37 page prefix
    hs=[h for h in hits if h.split(':')[1][:2] in ('17','27','37')]
    print(a, ' '.join(hs))
