import re,sys
src=open(''+__import__('os').path.join(__import__('os').path.dirname(__file__),'mame','cpu16dasm.cpp')+'').read()
tab=src[src.index('s_opinfo[4][256]'):src.index('s_regset')]
ents=re.findall(r'\{ "([^"]*)", cpu16_disassembler::mode::(\w+), ([^}]*)\}',tab)
assert len(ents)==1024,len(ents)
OP=[ents[i*256:(i+1)*256] for i in range(4)]
REG=["d","e","x","y","z","k","cc"]
D=open(sys.argv[1] if len(sys.argv)>1 else 'flash.bin','rb').read()
def r16(a): return (D[a]<<8)|D[a+1]
def s8(v): return v-256 if v&0x80 else v
def s16(v): return v-65536 if v&0x8000 else v
def sgn(v):
    v=s16(v); return ('-' if v<0 else '')+f"${abs(v):X}"
def dis(pc):
    op=r16(pc)
    page=((op>>12)&3) if (op&0xcf00)==0x0700 else 0
    name,mode,flags=OP[page][(op>>8) if page==0 else (op&0xff)]
    R='xyz'
    if mode=='UND': return 2,f"fdb ${op:04X}",None
    if mode=='INH': return 2,name,None
    if mode=='IMM':
        if page==0: return 2,f"{name} #${op&0xff:02X}",None
        return 4,f"{name} #${r16(pc+2):04X}",r16(pc+2)
    if mode=='IMMS':
        if page==0: return 2,f"{name} #{s8(op&0xff)}",None
        return 4,f"{name} #{s16(r16(pc+2))}",r16(pc+2)
    if mode=='REGM':
        regs=[REG[i] for i in range(7) if ((op>>(6-i))&1 if (op>>8)&1 else (op>>i)&1)]
        return 2,f"{name} {','.join(regs) or '0'}",None
    if mode=='XYO': return 2,f"{name} {op>>4&15},{op&15}",None
    if mode=='IND':
        if page==0: return 2,f"{name} ${op&0xff:02X},{R[(op>>12)&3] if (op>>12)&3<3 else '?'}",None
        return 4,f"{name} {sgn(r16(pc+2))},{R[(op>>4)&3] if (op>>4)&3<3 else '?'}",None
    if mode=='IND20': return 4,f"{name} ${(op&15)<<16|r16(pc+2):05X},{R[(op>>12)&3]}",None
    if mode=='EXT':
        a=r16(pc+2)
        if (op&0xfffe)==0x37fe: return 6,f"{name} ${a:04X},${r16(pc+4):04X}",a
        return 4,f"{name} ${a:04X}",a
    if mode=='EXT20':
        t=(op&15)<<16|r16(pc+2); return 4,f"{name} ${t:05X}",('J',t)
    if mode=='E': return 2,f"{name} e,{R[(op>>4)&3]}",None
    if mode=='REL':
        if page==0: return 2,f"{name} ${(pc+6+s8(op&0xff))&0xfffff:05X}",None
        return 4,f"{name} ${(pc+6+s16(r16(pc+2)))&0xfffff:05X}",None
    if mode=='BIT':
        if page!=0:
            o=r16(pc+2); return 4,f"{name} ${o&0xff:02X},{R[(op>>4)&3]}, #${o>>8:02X}",None
        if op>=0x8000:
            o=r16(pc+2); return 4,f"{name} ${o>>8:02X},{R[(op>>12)&3]}, #${op&0xff:02X}, ${(pc+6+s8(o&0xff))&0xfffff:05X}",None
        rr=(op>>12)&3
        base=f"{sgn(r16(pc+2))},{R[rr]}" if rr!=3 else f"${r16(pc+2):04X}"
        if (op>>9)&1: return 6,f"{name} {base}, #${op&0xff:02X}, ${(pc+6+s16(r16(pc+4)))&0xfffff:05X}",None
        return 4,f"{name} {base}, #${op&0xff:02X}",None
    if mode=='BIT16':
        rr=(op>>4)&3
        base=f"{sgn(r16(pc+2))},{R[rr]}" if rr!=3 else f"${r16(pc+2):04X}"
        return 6,f"{name} {base}, #${r16(pc+4):04X}",None
    if mode=='IXP':
        if (op>>9)&1: return 4,f"{name} ${r16(pc+2):04X}, ${op&0xff:02X},x",None
        return 4,f"{name} ${op&0xff:02X},x, ${r16(pc+2):04X}",None
    return 2,f"?? {mode}",None
CALN={}
try:
    import json
    for l in open('/home/claude/hunt/names.txt'):
        l=l.strip()
        if l and not l.startswith('#'):
            a,n=l.split(None,1); CALN[int(a,16)]=n
except FileNotFoundError: pass
def run(a,b):
    pc=a
    while pc<b:
        n,t,ref=dis(pc)
        c=''
        if isinstance(ref,int) and 0x2000<=ref<0x42ab:
            c=f"   ; CAL[{ref:04X}]"+(" "+CALN[ref] if ref in CALN else '')
        print(f"{pc:05X}: {D[pc:pc+n].hex(' '):18} {t}{c}")
        pc+=n
if __name__=='__main__':
    for spec in sys.argv[1:]:
        a,b=spec.split(':'); a=int(a,16); b=int(b,16)
        run(a, a+b if b<a else b)
        print('-----')
