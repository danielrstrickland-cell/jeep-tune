import sys
a=int(sys.argv[1],16); b=int(sys.argv[2],16)
for l in open('/home/claude/hunt/all.asm'):
    x=int(l[:5],16)
    if a<=x<b: print(l.rstrip()[:95])
    if x>=b: break
