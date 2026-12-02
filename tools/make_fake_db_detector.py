import onnx, sys
from onnx import helper, TensorProto
x = helper.make_tensor_value_info("x", TensorProto.FLOAT, [1, 3, "h", "w"])
y = helper.make_tensor_value_info("p", TensorProto.FLOAT, [1, 1, "h", "w"])
nodes = [
    helper.make_node("ReduceMean", ["x", "axes"], ["m"], keepdims=1),
    helper.make_node("Mul", ["m", "k"], ["s"]),
    helper.make_node("Sigmoid", ["s"], ["p"]),
]
init = [helper.make_tensor("axes", TensorProto.INT64, [1], [1]), helper.make_tensor("k", TensorProto.FLOAT, [], [-4.0])]
g = helper.make_graph(nodes, "fake-db", [x], [y], init)
m = helper.make_model(g, opset_imports=[helper.make_opsetid("", 18)], producer_name="dp.vision.tests")
m.ir_version = 8
onnx.checker.check_model(m)
onnx.save(m, sys.argv[1])
