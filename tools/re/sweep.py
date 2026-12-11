exec(open('/home/claude/hunt/dis16.py').read().split("if __name__")[0])
import sys
with open('/home/claude/hunt/all.asm','w') as f:
    for start,end in ((0x4300,0x10000),(0x10000,0x20000),(0x20000,0x30000),(0x30000,0x40000)):
        pc=start
        while pc<end-6:
            n,t,ref=dis(pc)
            c=''
            if isinstance(ref,int) and 0x2000<=ref<0x42ab: c=f"   ; CAL[{ref:04X}]"
            f.write(f"{pc:05X}: {D[pc:pc+n].hex(' '):18} {t}{c}\n")
            pc+=n
