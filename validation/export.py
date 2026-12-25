"""Publish only explicit labels, relative test paths and categorical outcomes. No tracebacks."""
from pathlib import Path
import json, csv, sys, os
APP=Path(__file__).resolve().parents[1]
BASE=APP/'.build'
ids=('977e76a087104d7c8ac5e96461df1277','1fdea95438ba4486b4fd6410d6ac28ba','4678c5a7e3874fa5b9a6a7a865c9c0b8')
def read(i,thing='results'):
    return json.loads((BASE/('trial-'+ids[i])/(thing+'.json')).read_text(encoding='utf8'))
data=[read(i) for i in range(3)]
a,b=read(1,'plan'),read(2,'plan')
assert a['checks']==b['checks'] and a['engine']!=b['engine']
assert [len(x) for x in data]==[30,17,17]
assert [sum(r.get('path_hit',False) for r in x) for x in data[1:]]==[8,14]
assert [sum(r['restored']==True for r in x) for x in data]==[18,5,14]
assert all(all(p['original_retested'] for p in r['experiments']) for x in data for r in x)
arms=[r['experiments'][-1]['arm'] for r in data[0] if r['group']=='file']
assert [arms.count(k) for k in ['light','original','extra']]==[9,7,2]
titles={
'A1':'启动脚本换用解释器','A2':'相同解释器不再搜索依赖目录','B1':'新增同名文件','B2':'同名文件早已存在，顺序变化',
'C1':'样式早已缺失，这次选择它','C2':'原先使用的样式丢失','D1':'依赖升级，调用方未变','D2':'调用方改回旧参数',
'E1':'依赖原本不在，这次启用外部编码','E2':'移走原有依赖','F1':'设置中关闭表格扩展','F2':'程序改为读取原有空设置',
'G1':'未使用的样式缺失','G2':'无关代码注释变化','G3':'已用文件注释变化','G4':'没有变化',
'G5':'格式错误的任务输入','G6':'不存在的样式请求','G9':'搜索路径和扩展同时缺失','G10':'同名文件和扩展缺失',
'G11':'脚注扩展缺失','G12':'扩展注册类名变化','G13':'扩展和安装清单均缺失','G14':'扩展缺失且清单被改写',
'G15':'文件和输入同时变化','G16':'输入有误且原组件损坏','G17':'改回任一启动条件均可恢复','G18':'只有历史摘要，无旧字节',
'G20':'样式原本就缺失，只有输入变化','G21':'备用工厂改名但不影响目标'}
groups={'file':'文件故障','input':'任务输入','healthy':'正常对照','interaction':'输入与文件共同触发','both':'多重故障','alternative':'存在多个解法','incomplete':'缺少原件'}
captions={'light':'首项，仅轻量记录','original':'首项或整组，使用原件','extra':'另补清单缺失项'}
out=[['批次','案例','案例类型','受控操作','原任务成功','本次成功','界面线索类别','排序首项（测试相对路径）','唯一首项精确命中','副本试验','是否通过目标','选中项数','使用外部内容数','原目录复测仍失败']]
for i,rows in enumerate(data):
    for r in rows:
        tr=r['experiments']
        desc=r.get('title') or titles[r['key']]
        output=[['开发回归','追加首次','追加修正后'][i],r['key'],groups[r['group']],desc,'是','是' if r['initial'] else '否',r['badge'],
            r['ranks'][0][1] if r['ranks'] else '无',('是' if r.get('path_hit') else '否') if i and r['group']=='file' else '未计分',
            ' / '.join(captions[p['arm']] for p in tr) or '未尝试',
            ' / '.join('是' if p['success'] else '否' for p in tr) or '未验证',
            ' / '.join(str(len(p['selected'])) for p in tr),
            ' / '.join(str(p['supplied']) for p in tr),
            '是' if tr else '未验证']
        assert all('\n' not in s and '\\' not in s and ':' not in s and not s.startswith(('=','-','+','@')) for s in output)
        out.append(output)
dest=APP/'docs/Results.csv'
with dest.open('x',encoding='utf-8-sig',newline='') as stream:csv.writer(stream).writerows(out)
print('Checked',len(out)-1,'rows. Identical transfer inputs across revisions.')
print('Replays',sum(len(r['experiments']) for x in data for r in x))
for i in [1,2]:
    print(i,[x['key'] for x in data[i] if x['group']=='file' and x['restored']])

