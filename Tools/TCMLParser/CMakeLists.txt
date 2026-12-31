# TCMLParser: compiles the UI scripts (.tsc) into Game/TClientCmd.tif, and back. Windows only.
# Not part of the client's build: .\Client\build.ps1 -Target TCMLParser

add_executable(TCMLParser WIN32
    DefineValue.cpp
    DefineValues.cpp
    Node.cpp
    NodeAttribute.cpp
    TCMLParser.cpp
    TCMLParserDlg.cpp
    UsedDefine.cpp
    TCMLParser.rc
    res/TCMLParser.manifest
)
target_compile_definitions(TCMLParser PRIVATE WIN32 _WINDOWS NDEBUG)
target_link_libraries(TCMLParser PRIVATE tclient_options TCML EngineLib)
