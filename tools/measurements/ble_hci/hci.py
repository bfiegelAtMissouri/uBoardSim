# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""An HCI host over the radio sketch, for measuring controllers."""
import os,termios,time,struct,select,sys,tty
class Radio:
    def __init__(self,port,name=""):
        self.name=name; self.fd=os.open(port,os.O_RDWR|os.O_NOCTTY|os.O_NONBLOCK); tty.setraw(self.fd); self.b=bytearray(); self.items=[]; self.verbose=False
        time.sleep(.3); self.pump(.2); self.b.clear(); self.items.clear()
    def write(self,d):
        while d:
            try: n=os.write(self.fd,d); d=d[n:]
            except BlockingIOError: time.sleep(.001)
    def pump(self,t=0):
        r,_,_=select.select([self.fd],[],[],t)
        if r:
            try: self.b+=os.read(self.fd,8192)
            except BlockingIOError: pass
        while self.b:
            m=self.b[0]
            if m not in(0xA5,0xA6,0xA7): self.b.pop(0); continue
            if len(self.b)<5: break
            t0=struct.unpack_from("<I",self.b,1)[0]
            if m==0xA6: self.items.append(("sent",t0,b"")); del self.b[:5]; continue
            if m==0xA7:
                e=self.b.find(b"\n")
                if e<0: break
                self.items.append(("text",t0,bytes(self.b[5:e]).strip())); del self.b[:e+1]; continue
            if len(self.b)<8: break
            k=self.b[5]; 
            if k==4: n=3+self.b[7]
            elif k==2:
                if len(self.b)<10: break
                n=5+struct.unpack_from("<H",self.b,8)[0]
            else: self.b.pop(0); continue
            if len(self.b)<5+n: break
            self.items.append(("evt" if k==4 else "acl",t0,bytes(self.b[6:5+n]))); del self.b[:5+n]
    def wait(self,f,t=2):
        end=time.time()+t
        while True:
            for i,x in enumerate(self.items):
                if f(x): return self.items.pop(i)
            left=end-time.time()
            if left<=0: return None
            self.pump(min(left,.05))
    def cmd(self,op,p=b"",t=2):
        """Sends a command; returns (event bytes or None, microseconds from sending to the answer)."""
        self.write(bytes([1])+struct.pack("<HB",op,len(p))+p); s=self.wait(lambda x:x[0]=="sent",t)
        r=self.wait(lambda x:x[0]=="evt" and ((x[2][0]==0x0E and struct.unpack_from("<H",x[2],3)[0]==op) or (x[2][0]==0x0F and struct.unpack_from("<H",x[2],4)[0]==op)),t)
        return (r[2] if r else None,(r[1]-s[1])&0xffffffff if r and s else None)
    def acl(self,h,d,pb=0): self.write(bytes([2])+struct.pack("<HH",h|pb<<12,len(d))+d); self.wait(lambda x:x[0]=="sent",1)
    def info(self): self.write(b"V"); r=self.wait(lambda x:x[0]=="text"); return r and r[2].decode()
