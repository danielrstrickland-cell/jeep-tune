import sys,collections
d=open('/home/claude/data/flash.bin','rb').read()
CAL=(0x2000,0x42ab)
# count prefixes before any BE16 value inside cal range, found in code areas
pref=collections.Counter()
for i in range(2,len(d)-1):
    if CAL[0]<=i<CAL[1]: continue
    v=(d[i]<<8)|d[i+1]
    if CAL[0]<=v<CAL[1]:
        pref[d[i-2:i].hex()]+=1
for p,c in pref.most_common(40): print(p,c)
