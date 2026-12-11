import sys
D=open('/home/claude/data/flash.bin','rb').read()
def curve(a):
    h=D[a]; n=h&0x7f; sg=h&0x80
    pts=[(D[a+1+2*i], D[a+2+2*i]) for i in range(n)]
    if sg: pts=[(x, y-256 if y>127 else y) for x,y in pts]
    return n,sg,pts
for s in sys.argv[1:]:
    a=int(s,16); n,sg,p=curve(a)
    print(f"{a:04X} n={n}{' signed' if sg else ''}: "+' '.join(f"{x}:{y}" for x,y in p))
