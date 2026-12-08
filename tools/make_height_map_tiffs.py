# 生成 tests/DP.Vision.Tests/Assets/ThreeD 下的深度图 TIFF 样本（libtiff 写出的各种压缩/预测器组合）。
# 用法：python tools/make_height_map_tiffs.py tests/DP.Vision.Tests/Assets/ThreeD
import numpy as np, sys
from PIL import Image, TiffImagePlugin
out=sys.argv[1]
W,H=120,90
x=np.arange(W)[None,:]; y=np.arange(H)[:,None]
u16=((x*7+y*13)%65536).astype(np.uint16)
f32=(x*0.25-y*0.125+0.5).astype(np.float32)
f32[(y%11==0)&(x%17==0)]=np.nan
cases=[('u16_raw',u16,'raw',None),('u16_lzw',u16,'tiff_lzw',None),('u16_deflate_pred2',u16,'tiff_adobe_deflate',2),('u16_packbits',u16,'packbits',None),
       ('f32_raw',f32,'raw',None),('f32_lzw',f32,'tiff_lzw',None),('f32_deflate_pred3',f32,'tiff_adobe_deflate',3)]
TiffImagePlugin.WRITE_LIBTIFF=True
for name,arr,comp,pred in cases:
    im=Image.fromarray(arr)
    kw={'compression':comp}
    if pred: kw['tiffinfo']={317:pred}
    p=f'{out}/depth_{name}.tif'
    im.save(p,**kw)
    back=np.array(Image.open(p))
    ok=np.array_equal(back,arr,equal_nan=True) if arr.dtype==np.float32 else np.array_equal(back,arr)
    t=Image.open(p).tag_v2
    print(name, ok, t.get(259), t.get(317), t.get(278), len(t.get(273)))
