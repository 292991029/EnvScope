"""Re-evaluate the native engine on the earlier, read-only lab inputs.
The disposable test driver alone may run the exact, already reviewed lab scripts.
No user paths, CLI commands, downloads or installs. Not included with the EXE.
"""
from pathlib import Path
import hashlib, sys, subprocess, uuid, shutil, os, json, re, time
BASE=Path(__file__).resolve().parents[1]
ROOT=BASE.parent
WORK=BASE/'.build'
assert __debug__ and sys.flags.isolated and sys.dont_write_bytecode
assert WORK.resolve()==WORK and WORK.is_dir()
assert Path(sys.executable).samefile(ROOT/'lab/runtime/python.exe')
sys.path.insert(0,str(ROOT/'lab3'))
import fixtures as fx
from opinion import component
from labrun import env
BUILD=WORK/'Trial3.exe'
F,N=fx.load()
SESSION=uuid.uuid4().hex
TOP=WORK/('trial-'+SESSION)
TOP.mkdir()
TARGET=TOP/'target'
TARGET.mkdir()
(TOP/'scratch').mkdir()
(TOP/'origins').mkdir()
for source in [ROOT/'lab/cache/idna-3.10-py3-none-any.whl',ROOT/'lab/cache/click-8.1.8-py3-none-any.whl',
               ROOT/'lab2/downloads/markdown-3.8.2-py3-none-any.whl']:
    (TOP/'origins'/source.name).write_bytes(source.read_bytes())
(TOP/'origins/monokai.py').write_bytes(F[fx.STYLE])
OUT=TOP/'results.json'
print("Trial",SESSION,"input files",len(F),flush=True)
def put(tree):
    for key,b in tree.items():
        assert fx.parse_path(key)==key
        p=TARGET/key
        assert p.resolve().is_relative_to(TARGET)
        p.parent.mkdir(parents=True,exist_ok=True)
        with p.open('xb') as writer:writer.write(b)
def clean(p):
    assert p.is_dir() and p.resolve()==p and p.is_relative_to(TOP) and p!=TOP
    assert p==TARGET or p.parent==TOP/'data/Copies'
    for z in p.rglob('*'):
        assert not z.is_symlink() and not z.is_junction()
    shutil.rmtree(p)
def inspect(path,expected,complete=True):
    assert path.resolve()==path and path.is_relative_to(TOP)
    items=[]
    for root,dirs,files in os.walk(path,followlinks=False):
        root=Path(root)
        assert all(not (root/d).is_junction() and not (root/d).is_symlink() for d in dirs)
        items.extend(root/f for f in files)
    if complete: assert len(expected)==len(items),(len(expected),len(items))
    for p in items:
        name=p.relative_to(path).as_posix()
        assert name in expected and not p.is_symlink() and p.read_bytes()==expected[name],name
    assert expected['run.bat'] in (fx.bat('rt'),fx.bat('other rt'))
    for key in ('run.bat','rt/python.exe','other rt/python.exe','app/task.py'):
        assert (path/key).read_bytes()==expected[key]
    for rt in ('rt','other rt'):
        assert expected[rt+'/python.exe']==F['rt/python.exe']
def task(case,where,tree,inp,complete=True):
    inspect(where,tree,complete)
    temp=TOP/'scratch'/uuid.uuid4().hex
    temp.mkdir()
    e=env(temp)
    p=subprocess.run([e['COMSPEC'],'/d','/q','/c','run.bat'],cwd=where,
            input=inp,stdout=subprocess.PIPE,stderr=subprocess.PIPE,timeout=25,env=e,
            creationflags=subprocess.CREATE_NO_WINDOW|subprocess.BELOW_NORMAL_PRIORITY_CLASS)
    inspect(where,tree,complete)
    return fx.accepts(case.task,p.returncode,p.stdout),p.stderr.decode('utf-8','replace'),p.returncode
def call(arg):
    p=subprocess.run([str(BUILD),SESSION,arg],cwd=TOP,capture_output=True,timeout=100,
                     creationflags=subprocess.CREATE_NO_WINDOW|subprocess.BELOW_NORMAL_PRIORITY_CLASS)
    if p.returncode:raise RuntimeError(p.stderr.decode('utf8','replace')[:1500])
    return [line.split('\t') for line in p.stdout.decode('utf-8-sig').splitlines()]
def transition(a,b):
    for name in set(a)|set(b):
        if a.get(name)==b.get(name):continue
        p=TARGET/name
        assert p.resolve().is_relative_to(TARGET) and fx.parse_path(name)==name
        if name in a:
            assert p.read_bytes()==a[name]
            p.unlink()
        if name in b:
            p.parent.mkdir(parents=True,exist_ok=True)
            with p.open('xb') as out:out.write(b[name])
    for d in sorted((p for p in TARGET.rglob('*') if p.is_dir()),key=lambda z:-len(z.parts)):
        if not any(d.iterdir()):d.rmdir()
def run_case(c,previous):
    transition(previous,c.old)
    ok,_,_=task(c,TARGET,c.old,c.before)
    assert ok, (c.key,'old unexpectedly failed')
    start=time.perf_counter()
    (TOP/'input.json').write_bytes(c.before)
    state=call('record')[0]
    assert len(state)==5 and state[4]=='0'
    data=dict(key=c.key,group=c.group,goal=c.goal,clips=int(state[2]),old_gaps=int(state[3]),files=int(state[1]))
    data['save_ms']=round((time.perf_counter()-start)*1000)
    transition(c.old,c.now)
    current,trace,code=task(c,TARGET,c.now,c.after)
    assert current==(c.group=='healthy'),(c.key,current,trace[-220:])
    log=TOP/'trace.txt'
    (TOP/'input.json').write_bytes(c.after)
    log.write_text(trace,encoding='utf8')
    data.update(initial=current,rc=code,exception=trace.strip().splitlines()[-1][:210] if trace.strip() else '')
    if c.mode=='fixed' and c.group=='file':(TOP/'attempt').touch()
    result=call(state[0])
    if (TOP/'attempt').exists():(TOP/'attempt').unlink()
    signal,module,badge,message,gaps=result[0]
    ranks=[(int(x[1]),x[2],component(x[2]),x[3]=='1',x[4]) for x in result[1:] if x[0]=='rank']
    top=ranks[0][2] if ranks else None
    copies=[x for x in result if x[0]=='copy']
    data.update(signal=signal,module=module,badge=badge,message=message,gaps=int(gaps),ranks=ranks,
                hit=bool(top in c.goal),first=top,attempted=False,restored=None)
    data['experiments']=[]
    for row in copies:
        copy=row[1]
        assert re.fullmatch(r'\d{8}-\d{6}-[0-9a-f]{8}',copy)
        path=TOP/'data/Copies'/copy
        selection=row[4].split('|')
        projected=fx.replace(c.now,{x:c.old.get(x) for x in selection})
        restored,trace2,rc2=task(c,path,projected,c.after,False)
        if not restored:
            print("Replica",rc2,trace2[-640:],flush=True)
            data['error_on_copy']=trace2[-640:]
        still_broken,_,_=task(c,TARGET,c.now,c.after)
        assert not still_broken
        data['experiments'].append(dict(arm=row[3],selected=selection,supplied=int(row[5]),
            success=restored,original_retested=not still_broken,files=int(row[2])))
        data.update(attempted=True,restored=restored)
        clean(path)
    inspect(TARGET,c.now)
    return data
def main():
    results=[]
    source={}
    for c in fx.cases(F,N):
        if len(sys.argv)>1 and c.key not in sys.argv[1:]:continue
        if c.mode not in ('fixed','no_bytes'):continue
        data=run_case(c,source)
        results.append(data)
        source=c.now
        OUT.write_text(json.dumps(results,ensure_ascii=False,indent=2),encoding='utf8')
        print(c.key,data['signal'],data['badge'],data['first'],data['ranks'][0][0] if data['ranks'] else '-',
              [(x['arm'],len(x['selected']),x['success']) for x in data['experiments']],flush=True)
    clean(TARGET)
    for group in ('file','input','healthy','both','interaction','incomplete','alternative'):
        rows=[x for x in results if x['group']==group]
        print(group,len(rows),'hit',sum(x['hit'] for x in rows),'copied',sum(x['attempted'] for x in rows),'restored',sum(x['restored']==True for x in rows))
if __name__=='__main__':main()
