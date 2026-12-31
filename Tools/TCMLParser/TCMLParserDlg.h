// TCMLParserDlg.h : the tool's window, and its compile / decompile work
//

#pragma once
#include "Resource.h"
#include "DefineValues.h"
#include "Node.h"

// True when the tool runs from the command line: no window, no message box.
extern bool g_bBatch;


class CTCMLParserDlg
{
public:
	CTCMLParserDlg();

	INT_PTR DoModal( HINSTANCE hInstance);

	// Compile a .tsc into a v2 .tif (identical image-list children stored once, see TCML_TIF_V2_MAGIC).
	BOOL CompileTIF( LPCSTR szSRC, LPCSTR szDEST);

	// Decompile m_strDEST (v1 or v2) into DECOMPILED_*.tsc, in the current folder.
	BOOL Decompile();

	CString m_strDEST;
	CString m_strSRC;
	CString m_strHEADER;

private:
	static INT_PTR CALLBACK DlgPROC( HWND hWnd, UINT nMsg, WPARAM wParam, LPARAM lParam);
	void OnInitDialog( HWND hWnd);
	BOOL OnCommand( WORD wID);
	void Message( LPCSTR szTEXT);

	void LoadHeaders();
	BOOL LoadFrames();
	Node ConvertFrame(FILE *pFILE, bool isFrame, int level);
	void SkipFRAME( FILE *pFILE);

	HWND m_hWnd;
	CString m_strDESTFOLDER;
	CString m_strSRCFOLDER;
	DefineValues defineValues;

	// v2 decompile: file offset + child count of each shared child list
	std::vector<long> m_vSHAREDPOS;
	std::vector<int> m_vSHAREDCOUNT;
};
