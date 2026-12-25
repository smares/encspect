"""cmpw.py <winamp dir> <dump dir>: Winamp's 16-bit WAV against Encspect's float dump (one file per name)."""
import sys,os,glob,json,re,numpy as np,wave
from concurrent.futures import ProcessPoolExecutor
W,D=sys.argv[1:3]
def ref(p):
    with wave.open(p) as w: 
        x=w.readframes(w.getnframes()); c=w.getnchannels()
        if w.getsampwidth()==2: return np.frombuffer(x,'<i2').reshape(-1,c).astype(np.float64)
        u=np.frombuffer(x,np.uint8).reshape(-1,3); v=np.zeros((len(u),4),np.uint8); v[:,1:]=u; return (v.view('<i4').reshape(-1,c)>>8)/256.0
def lagof(e,r):
    # best offset of r in e's time line by correlation of the sum over channels
    c=e.shape[1] if e.shape[1]==r.shape[1] else 1
    a=(e[:,:c]).sum(1)[:60000]; b=(r[:,:c]).sum(1)[:60000]
    n=1<<int(np.ceil(np.log2(len(a)+len(b)+1))); x=np.fft.irfft(np.fft.rfft(a,n)*np.conj(np.fft.rfft(b,n)),n); k=int(np.argmax(x)); return k-n if k>n//2 else k
def one(m):
    j=json.load(open(m)); name=re.sub(r'^\d+-|\.mp3\.pcm\.json$','',os.path.basename(m)); g=glob.glob(f'{W}/*_{name}.wav')
    if not g: return name,'no wav'
    r=ref(g[0]); q=j['streams'][0]; e=np.fromfile(os.path.join(D,'raw',q['pcm']) if os.path.exists(os.path.join(D,'raw',q['pcm'])) else os.path.join(os.path.dirname(m),q['pcm']),'<f4').astype(np.float64).reshape(-1,q['channels'])*32768
    if e.shape[1]!=r.shape[1]: return name,f'channels {e.shape[1]} against {r.shape[1]}',e.shape[0],r.shape[0]
    if len(r)==0: return name,'empty wav'
    best=None
    for lag in sorted({0,529,1105,1681,2257,len(e)-len(r),lagof(e,r)}):
        a=e[max(lag,0):]; b=r[max(-lag,0):]; n=min(len(a),len(b))
        if n<=0: continue
        t=np.clip(a[:n],-32768,32767); d=t-b[:n]; o=np.abs(np.clip(np.floor(a[:n]+.5),-32768,32767)-np.clip(np.floor(b[:n]+.5),-32768,32767))
        f=dict(lag=lag,n=n,max=float(np.abs(d).max()),equal=float((o==0).mean()*100),over1=int((o>1).sum()),mean=float(d.mean()),dlen=len(e)-len(r))
        w=np.flatnonzero((o>1).any(1)); f['frames']=sorted({int(v+max(lag,0))//1152 for v in w})[:8]; f['nframes']=len({int(v+max(lag,0))//1152 for v in w}); f['chan']=(o>1).sum(0).tolist()
        if best is None or f['equal']>best['equal']: best=f
    return name,best
if __name__=='__main__':
    M=sorted(glob.glob(f'{D}/**/*.pcm.json',recursive=True))
    with ProcessPoolExecutor(2) as x: R=list(x.map(one,M))
    json.dump(R,open(f'{W}.json','w'))
    G=[r for r in R if isinstance(r[1],dict)]; N=sum(r[1]['n'] for r in G)
    print(len(G),'compared, equal %.4f%%'%(sum(r[1]['equal']*r[1]['n'] for r in G)/max(N,1)),'samples',N*6,'files over 1:',sum(r[1]['over1']>0 for r in G))
    import collections; print('lags',collections.Counter(r[1]['lag'] for r in G).most_common(12)); print('length differences',collections.Counter(r[1]['dlen'] for r in G).most_common(12))
    print('others',[r for r in R if not isinstance(r[1],dict)][:40])
    for r in sorted(G,key=lambda r:-r[1]['max'])[:30]: print(r)
