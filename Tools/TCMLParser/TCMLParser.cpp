// TCMLParser.cpp : entry point
//
//   TCMLParser.exe                                            the window
//   TCMLParser.exe /compile <source.tsc> <TClientCmd.tif>     writes a v2 .tif (shared image lists)
//   TCMLParser.exe <TClientID.h> <TClientCmd.tif> [folder]    decompiles a v1 or v2 .tif into
//                                                             DECOMPILED_FRAMES/FONTS/DEFINES.tsc
// From the command line the exit code is 0 when it worked, 1 otherwise.

#include "stdafx.h"
#include "TCMLParserDlg.h"

static BOOL RunBatch()
{
	CTCMLParserDlg dlg;

	if( __argc >= 4 && _stricmp( __argv[1], "/compile") == 0 )
		return dlg.CompileTIF( __argv[2], __argv[3]);

	dlg.m_strHEADER = __argv[1];
	dlg.m_strDEST = __argv[2];
	if( __argc >= 4 )
		SetCurrentDirectoryA(__argv[3]);

	return dlg.Decompile();
}

int WINAPI WinMain( HINSTANCE hInstance, HINSTANCE, LPSTR, int)
{
	try
	{
		if( __argc >= 3 )
		{
			g_bBatch = true;
			return RunBatch() ? 0 : 1;
		}

		CTCMLParserDlg dlg;
		dlg.DoModal(hInstance);
		return 0;
	}
	catch( CFileException *pERROR)
	{
		CString strTEXT;

		strTEXT.Format( "Can't write %s", (LPCTSTR) pERROR->m_strFileName);
		if(g_bBatch)
			OutputDebugStringA("TCMLParser: " + strTEXT + "\n");
		else
			MessageBoxA( NULL, strTEXT, "TCMLParser", MB_OK | MB_ICONERROR);

		pERROR->Delete();
		return 1;
	}
}
