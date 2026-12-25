import sys
print('ready')
for line in sys.stdin:
    act=line.strip()
    if act=='sql':
        import sqlite3
        db=sqlite3.connect(':memory:')
        print(db.execute('select 42').fetchone()[0])
    elif act=='bad':
        try:db.execute('select * from absent')
        except sqlite3.OperationalError as e:print(str(e))
    elif act=='zip':
        import lzma
        assert lzma.decompress(lzma.compress(b'example'))==b'example'
        print('ok')
    elif act=='image':
        from pathlib import Path
        import numpy as np
        sys.path.insert(0,sys.argv[1])
        import cv2
        assert cv2.__version__=='4.10.0'
        grid=np.zeros((21,21),dtype=np.uint8)
        grid[3:18,8:13]=255
        grid[8:13,3:18]=255
        path=Path('../input.bin')
        if not path.exists():path.write_bytes(grid.tobytes())
        raw=np.frombuffer(path.read_bytes(),dtype=np.uint8).reshape(21,21)
        _,threshold=cv2.threshold(raw,128,255,cv2.THRESH_BINARY)
        Path('../threshold.bin').write_bytes(threshold.tobytes())
        if not hasattr(cv2,'ximgproc'):print('missing ximgproc')
        else:
            thin=cv2.ximgproc.thinning(raw)
            Path('../thin.bin').write_bytes(thin.tobytes())
            print(np.count_nonzero(thin))
    elif act=='quit':break
