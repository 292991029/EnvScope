"""Materialize only this project's immutable test archive, in a fresh local scratch tree.
No program from the restored tree is executed, no files are written in previous labs.
"""
import sys, time, os, uuid, hashlib
from pathlib import Path
BASE=Path(__file__).resolve().parents[1]
ROOT=BASE.parent
SCRATCH=BASE/'.build'
assert __debug__ and sys.flags.isolated and sys.dont_write_bytecode
assert SCRATCH.resolve()==SCRATCH and Path(sys.executable).samefile(ROOT/'lab/runtime/python.exe')
sys.path.insert(0,str(ROOT/'lab2'))
from offline import Store
archive=Store()
files=archive.entries()
session=uuid.uuid4().hex
target=SCRATCH/('volume-'+session)/'app'
target.mkdir(parents=True,exist_ok=False)
assert target.resolve()==target
print('Archive restore',session,len(files),flush=True)
start=time.perf_counter()
for index,(name,record) in enumerate(files.items(),1):
    dest=target/name
    assert dest.is_relative_to(target) and not {'..','.'}.intersection(dest.relative_to(target).parts)
    dest.parent.mkdir(parents=True,exist_ok=True)
    with dest.open('xb') as stream:
        for data in archive.stream(record):stream.write(data)
    os.utime(dest,ns=(record[1],record[1]))
    if index%5000==0:print(index,round(time.perf_counter()-start,2),flush=True)
archive.close()
print('Archive ready',len(files),round(time.perf_counter()-start,2),flush=True)
