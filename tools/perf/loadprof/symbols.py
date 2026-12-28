"""python symbols.py <label>: names the engine's functions in sample-<label>.txt and writes sample-<label>.pkl: [(ms, weight, [outermost..innermost names])], phases."""
import ctypes as C, sys, pickle, os, re
ROOT='D:/Repos/SailwindVirtualCrew/.harness/perf/'; label=sys.argv[1]
SY=r'D:\Program Files\Unity\Editor\Data\PlaybackEngines\windowsstandalonesupport\Variations\win64_nondevelopment_mono'
d=C.WinDLL('dbghelp'); H=C.c_void_p(4242)
d.SymSetOptions(0x2|0x10|0x4); d.SymInitializeW.argtypes=[C.c_void_p,C.c_wchar_p,C.c_int]; d.SymInitializeW(H,SY+';'+SY+r'\MonoBleedingEdge\EmbedRuntime',0)
d.SymLoadModuleExW.argtypes=[C.c_void_p,C.c_void_p,C.c_wchar_p,C.c_wchar_p,C.c_uint64,C.c_uint32,C.c_void_p,C.c_uint32]; d.SymLoadModuleExW.restype=C.c_uint64
class SI(C.Structure): _fields_=[('SizeOfStruct',C.c_uint32),('TypeIndex',C.c_uint32),('r',C.c_uint64*2),('Index',C.c_uint32),('Size',C.c_uint32),('ModBase',C.c_uint64),('Flags',C.c_uint32),('Value',C.c_uint64),('Address',C.c_uint64),('Register',C.c_uint32),('Scope',C.c_uint32),('Tag',C.c_uint32),('NameLen',C.c_uint32),('MaxNameLen',C.c_uint32),('Name',C.c_char*1024)]
d.SymFromAddr.argtypes=[C.c_void_p,C.c_uint64,C.POINTER(C.c_uint64),C.POINTER(SI)]
mods={}; nxt=0x100000000
def native(path,rva):
    global nxt
    if path not in mods:
        base=d.SymLoadModuleExW(H,None,path,None,nxt,os.path.getsize(path)*2,None,0); mods[path]=base; nxt+=0x10000000
    s=SI(); s.SizeOfStruct=88; s.MaxNameLen=1000; off=C.c_uint64()
    n=os.path.basename(path).split('.')[0]
    return n+'!'+(s.Name.decode('latin1') if mods[path] and d.SymFromAddr(H,mods[path]+rva,C.byref(off),C.byref(s)) else '?')
names={}; S=[]
for l in open(ROOT+f'sample-{label}.txt',encoding='utf-8',errors='replace'):
    p=l.rstrip('\n').split('\t')
    if p[0]=='F' and len(p)>3:
        if p[2]=='M': names[int(p[1])]=p[3]
        elif len(p)>4 and p[4]: names[int(p[1])]=native(p[3],int(p[4],16))
    elif p[0]=='S' and len(p)>2: S.append((int(p[1]),[int(x) for x in p[2].split()]))
out=[]
for i,(t,ids) in enumerate(S[:-1]): out.append((t,S[i+1][0]-t,[names.get(x,'??') for x in reversed(ids)]))
ph={}
for l in open(ROOT+f'loadprof-{label}.txt',encoding='utf-8',errors='replace'):
    p=l.rstrip('\n').split('\t')
    if len(p)>1 and (p[1].startswith('PHASE') or p[1].startswith('SCENE')): ph[p[1]]=int(p[0])
pickle.dump((out,ph),open(ROOT+f'sample-{label}.pkl','wb')); print(len(out),'samples',len(names),'names',ph)
