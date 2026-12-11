import re,sys
exec(open('/home/claude/hunt/dis16.py').read().split("if __name__")[0])
regions=[(0x400,0xD3C),(0x1000,0x17D0),(0xC800,0xFFD2),(0x10000,0x1EF1C),(0x20000,0x2B3F0)]
ins={}
for a,b in regions:
    pc=a
    while pc<b:
        n,t,ref=dis(pc); ins[pc]=(n,t); pc+=n
br=re.compile(r'^(l?b(ra|hi|ls|cc|cs|ne|eq|vc|vs|pl|mi|ge|lt|gt|le)|brclr|brset) .*\$([0-9A-F]{5})$')
out=[]
for pc,(n,t) in sorted(ins.items()):
    m=br.match(t)
    if not m: continue
    tgt=int(m.group(3),16)
    if tgt<pc and pc-tgt<0x100 and tgt in ins:
        body=[];p=tgt
        while p<=pc and p in ins:
            body.append((p,ins[p][1])); p+=ins[p][0]
        txt=' | '.join(x[1] for x in body)
        hasadd=any(re.match(r'(add|adc)[abde] (\$[0-9A-F]+|-?\$[0-9A-F]+|e),[xy]',x[1]) for x in body)
        hasidx=any(re.match(r'(ai[xy]|inx|iny)',x[1]) for x in body) or any(re.search(r',[xy]$',x[1]) for x in body)
        haseor=any(re.match(r'eor[abde]',x[1]) for x in body)
        hasshift=any(re.match(r'(ls|as|ro)[lr]',x[1]) for x in body)
        if (hasadd) or (haseor and hasshift):
            out.append((pc,tgt,body))
for pc,tgt,body in out:
    print(f"=== loop {tgt:05X}..{pc:05X}")
    for p,t in body: print(f"   {p:05X}: {t}")
