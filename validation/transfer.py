"""Additional controlled checks on a frozen native engine, separate from the 30 development cases.
Strict metric: top path exactly equals the only changed file that prevents the job. No credit for
same package, same directory, ties / score 0 or successful process exit with wrong application output.
"""
from pathlib import Path
import sys, json, hashlib
sys.path.insert(0,str(Path(__file__).resolve().parent))
import trials as t
from offline import Store
from fixtures import Example, replace, bat, paths, packed
t.BUILD=t.WORK/'Trial2.exe'
code_hash=hashlib.sha256(t.BUILD.read_bytes()).hexdigest()
entries=Store()
files=entries.entries()
data={k:b''.join(entries.stream(rec)) for k,rec in files.items() if k.startswith('site/') and
    k.split('/')[1].split('-',1)[0].lower() in ('packaging','jinja2','markupsafe','yaml','pyyaml')}
entries.close()
assert 'site/jinja2/filters.py' in data and 'site/yaml/__init__.py' in data and 'site/packaging/version.py' in data
APP='app/task.py'
OPT='options.json'
TEMPLATE='assets/page.j2'
YAML='rules.yaml'
BATCH='run.bat'
PTH='rt/python312._pth'
ALT='other rt/python312._pth'
SOURCE=b'''import json,sys
from pathlib import Path
def main():
    req=json.loads(sys.stdin.buffer.read())
    options=json.loads(Path("options.json").read_bytes())
    if req["operation"]=="version":
        from packaging.version import Version
        return Version("2.1.0")>Version("2.0")
    if req["operation"]=="render":
        from jinja2 import Template
        tpl=Template(Path("assets/page.j2").read_text(encoding="utf8"))
        return tpl.render(label=options["name"])=="Text: GREEN"
    if req["operation"]=="yaml":
        import yaml
        obj=yaml.safe_load(Path("rules.yaml").read_text(encoding="utf8"))
        return obj["color"]=="green"
    raise ValueError("unknown operation")
print(main())
'''
BASE={k:v for k,v in t.F.items() if k.startswith(('rt/','other rt/'))}
BASE.update(data)
BASE.update({BATCH:bat('rt'),PTH:paths('addons','site'),ALT:paths('addons','site'),APP:SOURCE,
             OPT:packed({'name':'green'}),TEMPLATE:b'Text: {{label|upper}}',YAML:b'color: green\n',
             'app/view.py':b'# view v1','panel.ini':b'theme=dark','addons/palette.py':b'colors=[]'})
for name in ('site/jinja2/filters.py',TEMPLATE,'site/yaml/scanner.py',YAML,'site/packaging/version.py'):
    (t.TOP/'origins'/name.rsplit('/',1)[-1]).write_bytes(BASE[name])
def change(source,patch):return replace(source,patch)
noise={'app/view.py':b'# view v2','panel.ini':b'theme=light','addons/palette.py':b'colors=["green"]'}
cases=[]
def make(key,title,job,path='',value=None,old=None,disturb=None,kind='file',new_input=None):
    old=BASE if old is None else old
    patch=disturb if disturb is not None else noise
    assert not path or path not in patch
    new=change(old,patch)
    if path:new=change(new,{path:value})
    before=packed({'operation':job})
    after=before if new_input is None else new_input
    cases.append(Example(key,title,'doc',old,new,before,after,(path,) if path else (),kind,'','fixed'))
make('H01','另一解释器没有安装目录','render',BATCH,bat('other rt'),old=change(BASE,{ALT:paths('addons')}))
make('H02','找不到原始依赖目录','version',PTH,paths('addons'))
make('H03','同名脚本挡住版本子模块','version','app/packaging.py',b'# plugin, no submodules')
make('H04','模板引擎少了过滤器模块','render','site/jinja2/filters.py')
make('H05','配置破损但调用栈文件只有注释改动','render',OPT,b'{"name":',disturb=dict(noise,**{APP:SOURCE+b'\n# whitespace only\n'}))
make('H06','YAML 内容变化，进程正常但颜色错误','yaml',YAML,b'color: red\n')
make('H07','模板被移除','render',TEMPLATE)
make('H08','模块文件缺失并有无关插件更新','yaml','site/yaml/scanner.py')
make('H09','调用代码拼错了接口名','yaml',APP,SOURCE.replace(b'yaml.safe_load(',b'yaml.not_present('))
make('H10','程序使用硬编码动态插入的同名模块','version','addons/packaging.py',b'not_version=1',
     old=change(BASE,{PTH:paths('site','addons'),APP:b'import sys; sys.path.insert(0,"addons")\n'+SOURCE}))
make('H11','应用调用的依赖原地发生行为变化','version','site/packaging/version.py',
     BASE['site/packaging/version.py']+b'\nVersion.__gt__ = lambda self,other: False\n')
make('H12','同名 YAML 脚本先被导入','yaml','addons/yaml.py',b'from pathlib import Path\n')
make('H13','无关改动，真正变化是任务输入','render',kind='input',new_input=b'{"operation":')
make('H14','同一任务正常，只有无关改动','version',kind='healthy')
make('H15','换用同一配置的另一解释器，任务仍正常','yaml',BATCH,bat('other rt'),kind='healthy')
make('H16','依赖目录完整但顺序变了','yaml',PTH,paths('addons','site'),
     old=change(BASE,{PTH:paths('site','addons'),'addons/yaml.py':b'not_the_real_module=True'}))
make('H17','实际模板字符串改错，不崩溃但内容不对','render',TEMPLATE,b'Text: {{label|lower}}')
def digest(tree):
    return hashlib.sha256(packed({k:hashlib.sha256(v).hexdigest() for k,v in tree.items()})).hexdigest()
def main():
    registry={'engine':code_hash,'checks':[{'key':c.key,'title':c.title,'type':c.group,'culprit':c.goal,'old':digest(c.old),
            'new':digest(c.now),'before':c.before.hex(),'after':c.after.hex()} for c in cases]}
    (t.TOP/'plan.json').write_bytes(packed(registry))
    print('Frozen',code_hash,hashlib.sha256(packed(registry)).hexdigest(),flush=True)
    results=[]
    previous={}
    for case in cases:
        assert hashlib.sha256(t.BUILD.read_bytes()).hexdigest()==code_hash
        r=t.run_case(case,previous)
        previous=case.now
        ranks=r['ranks']
        r['path_hit']=bool(case.group=='file' and ranks and ranks[0][1] in case.goal and ranks[0][0]>0 and
                          (len(ranks)<2 or ranks[0][0]>ranks[1][0]))
        r['title']=case.title
        results.append(r)
        t.OUT.write_text(json.dumps(results,ensure_ascii=False,indent=2),encoding='utf8')
        print(case.key,case.title,r['badge'],ranks[0][:2] if ranks else '-',r['path_hit'],r['restored'],flush=True)
    t.clean(t.TARGET)
    tests=[r for r in results if r['group']=='file']
    print('File cases',len(tests),'exact top',sum(r['path_hit'] for r in tests),'restored',sum(r['restored'] is True for r in tests),
          'attempted',sum(r['attempted'] for r in tests))
if __name__=='__main__':main()
