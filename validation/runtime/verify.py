"""Windows P1 lab, Python 3.11+, local inputs only. No target survives the lab."""
import sys, os, json, subprocess as sp, hashlib, tempfile, zipfile, shutil, platform, time, contextlib, threading, statistics
from pathlib import Path
BASE=Path(__file__).resolve().parent
FX=Path(os.environ['WINDIR'])/'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
def sha(p):
    with p.open('rb') as f:return hashlib.file_digest(f,'sha256').hexdigest()
def save(p,obj):
    p.write_text(json.dumps(obj,ensure_ascii=False,indent=2),encoding='utf8')
def emit(p,s):
    p.stdin.write((s+'\n').encode());p.stdin.flush()
def read(p):
    line=p.stdout.readline()
    if not line:raise RuntimeError('child stopped')
    return line.decode('utf8').strip()
@contextlib.contextmanager
def run(cmd,wd):
    env=os.environ.copy()
    for key in ('HOME','USERPROFILE','TEMP','TMP','APPDATA','LOCALAPPDATA'):env[key]=str(tmp)
    with sp.Popen(cmd,cwd=wd,env=env,stdin=sp.PIPE,stdout=sp.PIPE,stderr=sp.STDOUT,creationflags=sp.CREATE_NO_WINDOW) as p:
        watchdog=threading.Timer(240,p.kill);watchdog.start()
        try:yield p
        finally:
            if not p.stdin.closed:p.stdin.close()
            try:p.wait(timeout=8)
            except sp.TimeoutExpired:p.kill();p.wait()
            watchdog.cancel()
def get(host,cmd):
    if cmd:emit(host,cmd)
    return json.loads(read(host))
@contextlib.contextmanager
def observer(folder,exe):
    with run([tmp/'Probe.exe',product,exe],folder) as host:
        first=get(host,None)
        assert first['errors']==first['weak']==0 and first['start']==exe,first
        yield host
        assert get(host,'rescan')=={'errors':0,'changes':0}
def capture(host,p,name,pin=False):
    assert p.poll() is None
    state=get(host,('pin ' if pin else 'take ')+str(p.pid))
    assert state.get('ok') and p.poll() is None,state.get('error',state.get('warning'))
    assert all(not m['path'] or ':' not in m['path'] for m in state['modules'])
    # Probe uses a fixed synthetic task label. Check only the formatted payload,
    # not the lab's local module inventory, which intentionally names fixtures.
    if state.get('brief'):
        brief=state['brief']
        assert '共 '+str(len(state['rows']))+' 组' in brief
        assert '任务完成后' not in brief.replace(' ','')
        assert all(r['name'].lower() not in brief.lower() for r in state['rows'])
        # OS modules (e.g. apphelp.dll) may also disappear between samples.
        prior_only=sum(r['now']=='—' for r in state['rows'])
        now_only=sum(r['before']=='—' for r in state['rows'])
        assert f'仅对照观察到 {prior_only}，仅本次观察到 {now_only}，' in brief
        assert not any(c in brief for c in ('/',chr(92),'@'))
        if name=='native-U':assert prior_only>=1
        if name=='native-C':assert '不同路径的扫描内容相同' in brief
        expected={
            'native-B':'包内扫描摘要不同 1（路径不同 1',
            'native-C':'包内扫描摘要相同 1（其中路径不同 1',
            'native-X':'包内转包外 1',
            'native-U':f'仅对照观察到 {prior_only}，',
            'sql-b':'包内扫描摘要不同 1（路径不同 1',
            'image-b':'包内扫描摘要不同 1（路径不同 1',
            'py-error':'包内扫描摘要不同 0',
        }
        if name in expected:
            assert expected[name] in brief,(name,brief)
            summary.setdefault('brief_cases',[]).append(name)
    save(out/(name+'.json'),state)
    return state
def check_row(state,leaf,path,rank=None):
    rows=[r for r in state['rows'] if r['name'].lower()==leaf.lower()]
    if path=='absent':
        assert rows[0]['note']=='本次未观察到'
        return
    mod,=[m for m in state['modules'] if m['name'].lower()==leaf.lower()]
    assert mod['path']==path,mod
    if rank!=None:assert len(rows)==1 and rows[0]['rank']==rank,rows
def repeat(host,p,key):
    o=get(host,'repeat '+str(p.pid))
    assert len(o['durations'])==50
    o['median_ms']=round(statistics.median(o['durations']),3)
    o['p95_ms']=round(sorted(o['durations'])[47],3)
    assert o['after']-o['before']<=2,o
    save(out/(key+'.json'),o)
    print(key,{k:v for k,v in o.items() if k!='durations'},flush=True)
def native():
    lab=tmp/'native';app=lab/'app'
    for part in ('app/alias','app/good','app/other','outside'):(lab/part).mkdir(parents=True)
    for source in ('plugin.cpp','fixture.cpp'):shutil.copyfile(BASE/source,lab/source)
    vs=Path(os.environ['ProgramFiles(x86)'])/'Microsoft Visual Studio/18/BuildTools/Common7/Tools/VsDevCmd.bat'
    assert vs.is_file()
    cmd=(f'call "{vs}" -no_logo -arch=x64 -host_arch=x64'
        r' && cl /nologo /EHsc /MT fixture.cpp /Fe:app\lab.exe'
        r' && cl /nologo /MT /LD /DLAB_VALUE=42 plugin.cpp /Fe:app\good\LabCalc.dll'
        r' && cl /nologo /MT /LD /DLAB_VALUE=43 plugin.cpp /Fe:app\other\LabCalc.dll')
    sp.run(cmd,cwd=lab,shell=True,check=True,timeout=90)
    shutil.copyfile(app/'good/LabCalc.dll',app/'alias/LabCalc.dll')
    shutil.copyfile(app/'other/LabCalc.dll',lab/'outside/LabCalc.dll')
    (lab/'small.cs').write_text('class Small {static void Main(){System.Console.WriteLine("ok");System.Console.ReadLine();}}')
    sp.run([FX,'/nologo','/platform:x86','/out:app/small.exe','small.cs'],cwd=lab,check=True)
    with observer(lab,'lab.exe') as host:
        for mode,path,rank in [('A','good/LabCalc.dll',4),('B','other/LabCalc.dll',0),('C','alias/LabCalc.dll',3),('X',None,1),('N','good/LabCalc.dll',4),('U','absent',None),('Q',None,None)]:
            with run([app/'lab.exe'],app) as p:
                p.stdin.write(mode.encode());p.stdin.flush()
                val=read(p)
                assert val==('42' if mode in 'ACN' else '43')
                if mode!='Q':
                    view=capture(host,p,'native-'+mode,mode=='A')
                    check_row(view,'LabCalc.dll',path,rank)
                    if mode=='A':repeat(host,p,'small-stress')
                    emit(p,'')
                code=p.wait(timeout=8)
                assert code==(0 if mode in 'AC' else 1)
                if mode!='Q':assert '退出' in get(host,'stale')['error']
                else:
                    emit(host,'take '+str(p.pid))
                    # no live instance remaining, Find must have no such match
                    assert get(host,None).get('missing')
                summary['native'][mode]=dict(value=val,exit=code)
    with observer(lab,'small.exe') as host, run([app/'small.exe'],app) as p:
        assert read(p)=='ok'
        message=get(host,'take '+str(p.pid))['error']
        assert 'x64' in message
        summary['x86']=message
    print('native + exits + x86 OK',flush=True)
    refs=['/r:'+str(FX.parent/'WPF'/(n+'.dll')) for n in ('WindowsBase','PresentationCore','PresentationFramework')]
    sp.run([FX,'/nologo','/codepage:65001','/platform:x64','/r:System.Xaml.dll',*refs,'/out:Screen.exe',BASE/'Screen.cs'],cwd=tmp,check=True)
    with run([app/'lab.exe'],app) as a,run([app/'lab.exe'],app) as b:
        for child,mode,expected in [(a,b'A','42'),(b,b'B','43')]:
            child.stdin.write(mode);child.stdin.flush()
            assert read(child)==expected
        check=sp.run([tmp/'Screen.exe',product,str(a.pid),str(b.pid)],cwd=lab,check=True,timeout=60,stdout=sp.PIPE)
        summary['ui']=check.stdout.decode('ascii').strip()
        print(summary['ui'],flush=True)
        for child in [a,b]:emit(child,'')
    (lab/'runtime-pair.png').rename(out/'runtime-pair.png')
    if (lab/'runtime-brief.png').exists():
        (lab/'runtime-brief.png').rename(out/'runtime-brief.png')
        summary['brief']='verified changed digest and excluded component name and stage'
def unpack(prefix,folder):
    file,=[p for n,p in files.items() if n.startswith(prefix)]
    with zipfile.ZipFile(file) as z:z.extractall(folder)
def sql():
    lab=tmp/'sqlite';app=lab/'app'
    app.mkdir(parents=True)
    for name in ('sqlite3.exe','libreadline8.dll','libtermcap-0.dll','zlib1.dll'):shutil.copyfile(files[name],app/name)
    for k,v in [('a','6'),('b','5')]:unpack('sqlite_vec-0.1.'+v,app/k)
    with observer(lab,'sqlite3.exe') as host:
        for k in ['a','b']:
            with run([app/'sqlite3.exe','-init','NUL',':memory:'],app/k) as p:
                emit(p,".load ./sqlite_vec/vec0.dll\n.mode csv\n.once ../../distance.csv\nselect vec_distance_l2('[0,0]', '[3,4]');\n.print done")
                assert read(p)=='done'
                export=lab/'distance.csv'
                assert export.read_text().strip()=='5.0'
                export.rename(out/('distance-'+k+'.csv'))
                emit(p,"CREATE VIRTUAL TABLE items USING vec0(x float[2], genre text);\n.print done")
                answer=read(p)
                if k=='a':assert answer=='done'
                else:assert 'genre' in answer and read(p)=='done',answer
                emit(p,"SELECT vec_version();")
                version=read(p)
                assert version==('v0.1.6' if k=='a' else 'v0.1.5')
                state=capture(host,p,'sql-'+k,k=='a')
                check_row(state,'vec0.dll',k+'/sqlite_vec/vec0.dll',4 if k=='a' else 0)
                summary['sql'][k]=dict(version=version,result=answer)
                emit(p,'.quit')
    print('sqlite exports and feature control OK',flush=True)
def python():
    lab=tmp/'py';app=lab/'app'
    app.mkdir(parents=True)
    unpack('python-3',app);unpack('numpy-',app/'Lib')
    for k,prefix in [('a','opencv_contrib'),('b','opencv_python')]:unpack(prefix,app/k)
    (app/'python312._pth').write_text('python312.zip\n.\nLib\n')
    shutil.copyfile(BASE/'work.py',app/'work.py')
    with observer(lab,'python.exe') as host:
        code="import subprocess,sys; p=subprocess.Popen([sys.executable,'-B','-c','input()'],stdin=subprocess.PIPE); print(p.pid); input(); p.communicate(b'\\n')"
        with run([app/'python.exe','-B','-u','-c',code],app) as parent:
            pid=int(read(parent))
            assert get(host,'parent '+str(pid)+' '+str(parent.pid))=={'linked':True}
            emit(parent,'')
            assert parent.wait(timeout=6)==0
            summary['worker_identified']=True
        # Keep the two image workloads independent of the earlier SQLite / LZMA operations.
        for k in ['prep','a','b']:
            with run([app/'python.exe','-B','-u','work.py',k],app) as p:
                assert read(p)=='ready'
                if k=='prep':
                    start=capture(host,p,'py-start')
                    emit(p,'sql');assert read(p)=='42'
                    fine=capture(host,p,'py-sql',True)
                    emit(p,'bad');assert read(p)=='no such table: absent'
                    bad=capture(host,p,'py-error')
                    def paths(o):return sorted((m['path'] or 'external/'+m['name']) for m in o['modules'])
                    assert paths(fine)==paths(bad) and paths(fine)!=paths(start)
                    emit(p,'zip');assert read(p)=='ok'
                    zipped=capture(host,p,'py-compress')
                    assert set(paths(zipped))-set(paths(fine))
                    emit(p,'quit');assert p.wait(timeout=8)==0
                    continue
                emit(p,'image')
                result=read(p)
                assert result==('19' if k=='a' else 'missing ximgproc'),result
                summary['opencv'][k]=result
                state=capture(host,p,'image-'+k,k=='a')
                check={m['name'].lower() for m in state['modules']} & {'_sqlite3.pyd','_lzma.pyd'}
                if k=='a':initial=check
                else:assert check==initial
                check_row(state,'cv2.pyd',k+'/cv2/cv2.pyd',4 if k=='a' else 0)
                if k=='a':repeat(host,p,'large-stress')
                emit(p,'quit');assert p.wait(timeout=8)==0
                if k=='a':
                    assert sha(lab/'thin.bin')=='070a6b36b8b40856b211b30980f6e5ee2b37782b3780fe6577622580ee68d850'
                    (lab/'thin.bin').rename(out/'thin.bin')
                assert not (lab/'thin.bin').exists()
                assert sha(lab/'threshold.bin')==sha(lab/'input.bin')
                (lab/'threshold.bin').rename(out/('threshold-'+k+'.bin'))
        (lab/'input.bin').rename(out/'input.bin')
    print('embedded Python, SQLite, compression and CV OK',flush=True)
if __name__=='__main__':
    assert __debug__
    product=Path(sys.argv[1]).resolve()
    assert product.is_file()
    sources=[Path(z) for z in sys.argv[2:]]
    files={}
    for name,h in json.loads((BASE/'inputs.json').read_text()).items():
        path=next(p/name for p in sources if (p/name).is_file())
        assert sha(path)==h,name
        files[name]=path
    out=BASE/('result-'+time.strftime('%Y%m%d-%H%M%S'));out.mkdir()
    print(out.name,flush=True)
    summary=dict(product=sha(product),windows=platform.version(),native={},sql={},opencv={})
    with tempfile.TemporaryDirectory(dir=BASE) as work:
        tmp=Path(work)
        sp.run([FX,'/nologo','/platform:x64','/r:System.Web.Extensions.dll','/out:Probe.exe',BASE/'Probe.cs'],cwd=tmp,check=True)
        native();sql();python()
    assert sha(product)==summary['product']
    if 'brief' in summary:assert len(summary.get('brief_cases',[]))==7
    save(out/'result.json',summary)
