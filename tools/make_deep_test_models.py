"""Tiny ONNX models for the dl.network conformance tests (opset 13, static shapes, OpenCV DNN compatible).

classifier.onnx  x[1,3,32,32] -> logits[1,3] = 10 * mean over H,W of each channel (labels R,G,B for RGB input)
detector.onnx    x[1,3,64,64] -> YOLOv8-style [1,6,4] constant boxes (+0 * mean(x)), 2 classes
segmenter.onnx   x[1,3,32,32] -> [1,2,32,32]: background 0.5, foreground = channel 0
"""
import sys, os
import numpy as np
import onnx
from onnx import helper, TensorProto, numpy_helper

out = sys.argv[1]
os.makedirs(out, exist_ok=True)

def save(nodes, inputs, outputs, inits, name):
    g = helper.make_graph(nodes, name, inputs, outputs, inits)
    m = helper.make_model(g, opset_imports=[helper.make_opsetid("", 13)], producer_name="dp.vision.tests")
    m.ir_version = 7
    onnx.checker.check_model(m)
    onnx.save(m, os.path.join(out, name + ".onnx"))

x32 = helper.make_tensor_value_info("x", TensorProto.FLOAT, [1, 3, 32, 32])
save([helper.make_node("ReduceMean", ["x"], ["m"], axes=[2, 3], keepdims=0),
      helper.make_node("MatMul", ["m", "w"], ["logits"])],
     [x32], [helper.make_tensor_value_info("logits", TensorProto.FLOAT, [1, 3])],
     [numpy_helper.from_array((np.eye(3) * 10).astype(np.float32), "w")], "classifier")

boxes = np.array([
    [16, 17, 17, 48],   # cx
    [16, 16, 16, 40],   # cy
    [8, 8, 8, 10],      # w
    [8, 8, 8, 20],      # h
    [.9, .8, .1, .2],   # class 0
    [.1, .1, .7, .3],   # class 1
], dtype=np.float32).reshape(1, 6, 4)
x64 = helper.make_tensor_value_info("x", TensorProto.FLOAT, [1, 3, 64, 64])
save([helper.make_node("ReduceMean", ["x"], ["m"], axes=[1, 2, 3], keepdims=1),
      helper.make_node("Mul", ["m", "zero"], ["z"]),
      helper.make_node("Add", ["boxes", "z"], ["output0"])],
     [x64], [helper.make_tensor_value_info("output0", TensorProto.FLOAT, [1, 6, 4])],
     [numpy_helper.from_array(boxes, "boxes"), numpy_helper.from_array(np.zeros((1, 1, 1), np.float32), "zero")], "detector")

save([helper.make_node("Slice", ["x", "s0", "s1", "ax"], ["r"]),
      helper.make_node("Mul", ["r", "zero"], ["rz"]),
      helper.make_node("Add", ["rz", "half"], ["bg"]),
      helper.make_node("Concat", ["bg", "r"], ["seg"], axis=1)],
     [x32], [helper.make_tensor_value_info("seg", TensorProto.FLOAT, [1, 2, 32, 32])],
     [numpy_helper.from_array(np.array([0], np.int64), "s0"), numpy_helper.from_array(np.array([1], np.int64), "s1"),
      numpy_helper.from_array(np.array([1], np.int64), "ax"), numpy_helper.from_array(np.zeros((1, 1, 1, 1), np.float32), "zero"),
      numpy_helper.from_array(np.full((1, 1, 1, 1), .5, np.float32), "half")], "segmenter")
