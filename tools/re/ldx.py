import collections
d=open('/home/claude/data/flash.bin','rb').read()
out=[]
for i in range(0,len(d)-12):
    if 0x2000<=i<0x42ab: continue
    if d[i]==0x37 and d[i+1]==0xbc:
        v=(d[i+2]<<8)|d[i+3]
        if 0x2000<=v<0x42ab:
            out.append((i,v,d[i-6:i].hex(' '),d[i+4:i+14].hex(' ')))
jsr=collections.Counter()
for i,v,pre,post in out:
    # find first fa within post
    b=bytes.fromhex(post.replace(' ',''))
    k=b.find(b'\xfa')
    if k>=0 and k+4<=len(b): jsr[b[k:k+4].hex()]+=1
for t,c in jsr.most_common(30): print(t,c)
print(len(out))
import pickle; pickle.dump(out,open('/home/claude/hunt/ldx.pkl','wb'))
