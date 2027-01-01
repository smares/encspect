"""Tests of dts_integer_core.py by the check values of docs/design/dts-xll-core.md ("Check values"), which the analyzer's integer core gives too
(tests/Encspect.Tests/Formats/Dts/DtsIntegerCoreTests.cs): python3 scripts/ci/test_dts_integer_core.py"""
import os
import sys
sys.dont_write_bytecode = True
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "fixtures"))
import dts_integer_core

TABLES = {
    "Perfect": "11d8c2259b564f0084f3e530bad18b6d908a92aedfacb8879493a2bd2335bb11",
    "NonPerfect": "c0409159fbebc772abf0708151f1451a48a56658d8319cd4d0203f7c7bc5ee47",
    "Wide": "04c118b89c9f233537d40d15028daf12d1368730a795b4bf66afdb0262db42e2",
    "Lfe": "ab12a0b2df2b222c9a229f0e25f700d5bea67c40529547aca72dabe816465b22",
    "JointFactor": "2f0905aa99e7f414115081eeb0aeee86d5ddc495c0ca33fee0d434464d3a0940",
}
FILTER_BANKS = {
    "32-1-60000": ([70096, -48620, 73237, 161960], "cec4a2322df4c1d3694fab43b228eb5ddccf35f72596d6515a26d78e49ddd9b3"),
    "32-0-60000": ([91475, -65599, 98290, 146162], "a7595191552f2a88f3e65fcd879d5eb7139080059d91c8b02dcdfb6ddd9e657c"),
    "64-60000": ([35338, 117554, 17136, -112728], "a8bb8c3d5ebe3c2ef51b3e78b4ebedbcda0ef5728ff168ce55a59048a2a7b949"),
    "32-1-480000": ([-2559856, 1876133, -594948, -2271398], "80d904c9f15e8145f2c3d5b4cca0459f7e66d1e2a4c927a671c53ea90164a3ae"),
    "32-0-480000": ([-2354630, 1839141, -846882, -2157131], "d8aea8e6c70544e58cd316aeb9b14e423b1dbc7f8d5eac5f529a9c92bc519d51"),
    "64-480000": ([-2453492, -1556487, 989248, 1970223], "1535cf4eed915175cff45d3f5b4fc103fdb17efeab293618242b6dc5afb09f90"),
}
LFE = ([615, -5101, 1231, -4573], [8954, 9015, 9079, 9140], "fd1f87465460f07fe111e36eee289ee0573849d84b673e3e0178277f82df0e92")


def main():
    expected = {**TABLES, **FILTER_BANKS, "lfe": LFE}
    found = dts_integer_core.check_values()
    failed = [name for name, value in expected.items() if found.get(name) != value]
    for name in failed:
        print(f"FAIL {name}: {found.get(name)}")
    print(f"{len(expected) - len(failed)} of {len(expected)} check values")
    return 1 if failed or set(found) != set(expected) else 0


if __name__ == "__main__":
    sys.exit(main())
