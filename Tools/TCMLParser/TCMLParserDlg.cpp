// TCMLParserDlg.cpp : implementation file
//

#include "stdafx.h"
#include "TCMLParserDlg.h"

#include <commdlg.h>
#include <map>

// When TRUE the tool runs head-less (command-line batch); suppress all
// modal message boxes so an automated decompile does not block on a click.
bool g_bBatch = false;

#define TCMLPARSER_REGKEY		"Software\\Tachyon Engine\\TCMLParser\\Config"

// The fonts of a .tif: their fields and 4 unused bytes, without the pointer that ends TCML_LOGFONT
// (see TCMLParser::Load).
static const size_t TCML_TIF_FONT_SIZE = offsetof(TCML_LOGFONT, next);

static CString ReadCONFIG( LPCSTR szNAME)
{
	char szVALUE[MAX_PATH] = { 0 };
	DWORD dwSIZE = sizeof(szVALUE);

	if( RegGetValueA( HKEY_CURRENT_USER, TCMLPARSER_REGKEY, szNAME, RRF_RT_REG_SZ, NULL, szVALUE, &dwSIZE) != ERROR_SUCCESS )
		return CString();

	return CString(szVALUE);
}

static void WriteCONFIG( LPCSTR szNAME, const CString& strVALUE)
{
	RegSetKeyValueA( HKEY_CURRENT_USER, TCMLPARSER_REGKEY, szNAME, REG_SZ, (LPCSTR) strVALUE, strVALUE.GetLength() + 1);
}

static CString GetFOLDER( const CString& strPATH)
{
	return strPATH.Left(strPATH.ReverseFind('\\') + 1);
}

// Ask for a file; FALSE when the user cancels.
static BOOL PickFILE(
	HWND hWnd,
	BOOL bOPEN,
	LPCSTR szFILTER,
	LPCSTR szEXT,
	LPCSTR szNAME,
	const CString& strFOLDER,
	CString& strPATH)
{
	char szFILE[MAX_PATH];
	OPENFILENAMEA vOFN = { 0 };

	strcpy_s( szFILE, szNAME);
	vOFN.lStructSize = sizeof(vOFN);
	vOFN.hwndOwner = hWnd;
	vOFN.lpstrFilter = szFILTER;
	vOFN.lpstrFile = szFILE;
	vOFN.nMaxFile = MAX_PATH;
	vOFN.lpstrInitialDir = strFOLDER;
	vOFN.lpstrDefExt = szEXT;
	vOFN.Flags = OFN_EXPLORER | OFN_HIDEREADONLY | OFN_OVERWRITEPROMPT;

	if( !(bOPEN ? GetOpenFileNameA(&vOFN) : GetSaveFileNameA(&vOFN)) )
		return FALSE;

	strPATH = szFILE;
	return TRUE;
}

static INT_PTR CALLBACK AboutPROC( HWND hWnd, UINT nMsg, WPARAM wParam, LPARAM)
{
	if( nMsg == WM_COMMAND && (LOWORD(wParam) == IDOK || LOWORD(wParam) == IDCANCEL) )
		EndDialog( hWnd, IDOK);

	return nMsg == WM_INITDIALOG || nMsg == WM_COMMAND;
}


// CTCMLParserDlg

CTCMLParserDlg::CTCMLParserDlg()
{
	m_hWnd = NULL;
}

INT_PTR CTCMLParserDlg::DoModal( HINSTANCE hInstance)
{
	m_strDESTFOLDER = ReadCONFIG("DEST Folder");
	m_strSRCFOLDER = ReadCONFIG("SRC Folder");

	INT_PTR nRESULT = DialogBoxParamA( hInstance, MAKEINTRESOURCEA(IDD_TCMLPARSER_DIALOG), NULL, DlgPROC, (LPARAM) this);

	WriteCONFIG( "DEST Folder", m_strDESTFOLDER);
	WriteCONFIG( "SRC Folder", m_strSRCFOLDER);

	return nRESULT;
}

void CTCMLParserDlg::Message( LPCSTR szTEXT)
{
	if(g_bBatch)
		OutputDebugStringA(CString("TCMLParser: ") + szTEXT + "\n");
	else
		MessageBoxA( m_hWnd, szTEXT, "TCMLParser", MB_OK | MB_ICONEXCLAMATION);
}

INT_PTR CALLBACK CTCMLParserDlg::DlgPROC( HWND hWnd, UINT nMsg, WPARAM wParam, LPARAM lParam)
{
	CTCMLParserDlg *pDLG = (CTCMLParserDlg *) GetWindowLongPtrA( hWnd, DWLP_USER);

	switch(nMsg)
	{
	case WM_INITDIALOG	:
		SetWindowLongPtrA( hWnd, DWLP_USER, lParam);
		((CTCMLParserDlg *) lParam)->OnInitDialog(hWnd);
		return TRUE;

	case WM_COMMAND		:
		return pDLG && pDLG->OnCommand(LOWORD(wParam));

	case WM_SYSCOMMAND	:
		if( (wParam & 0xFFF0) == IDM_ABOUTBOX )
		{
			DialogBoxParamA( GetModuleHandleA(NULL), MAKEINTRESOURCEA(IDD_ABOUTBOX), hWnd, AboutPROC, 0);
			return TRUE;
		}
		break;
	}

	return FALSE;
}

void CTCMLParserDlg::OnInitDialog( HWND hWnd)
{
	HINSTANCE hInstance = GetModuleHandleA(NULL);
	HICON hIcon = LoadIconA( hInstance, MAKEINTRESOURCEA(IDR_MAINFRAME));
	HICON hFolder = LoadIconA( hInstance, MAKEINTRESOURCEA(IDI_ICON_FOLDER));
	HMENU hSysMenu = GetSystemMenu( hWnd, FALSE);
	char szABOUT[100];

	m_hWnd = hWnd;

	if( hSysMenu && LoadStringA( hInstance, IDS_ABOUTBOX, szABOUT, sizeof(szABOUT)) )
	{
		AppendMenuA( hSysMenu, MF_SEPARATOR, 0, NULL);
		AppendMenuA( hSysMenu, MF_STRING, IDM_ABOUTBOX, szABOUT);
	}

	SendMessageA( hWnd, WM_SETICON, ICON_BIG, (LPARAM) hIcon);
	SendMessageA( hWnd, WM_SETICON, ICON_SMALL, (LPARAM) hIcon);

	SendDlgItemMessageA( hWnd, IDC_BUTTON_DEST, BM_SETIMAGE, IMAGE_ICON, (LPARAM) hFolder);
	SendDlgItemMessageA( hWnd, IDC_BUTTON_SRC, BM_SETIMAGE, IMAGE_ICON, (LPARAM) hFolder);
	SendDlgItemMessageA( hWnd, IDC_BUTTON_HEADER, BM_SETIMAGE, IMAGE_ICON, (LPARAM) hFolder);
}

BOOL CTCMLParserDlg::OnCommand( WORD wID)
{
	switch(wID)
	{
	case IDC_BUTTON_SRC		:
		if( PickFILE( m_hWnd, TRUE, "Tachyon Script Files (*.tsc)\0*.tsc\0All Files (*.*)\0*.*\0", "tsc", "", m_strSRCFOLDER, m_strSRC) )
		{
			m_strSRCFOLDER = GetFOLDER(m_strSRC);
			SetDlgItemTextA( m_hWnd, IDC_EDIT_SRC, m_strSRC);
		}
		return TRUE;

	case IDC_BUTTON_DEST	:
		if( PickFILE( m_hWnd, FALSE, "T-Project Interface Data Files (*.tif)\0*.tif\0", "tif", "TClientCmd", m_strDESTFOLDER, m_strDEST) )
		{
			m_strDESTFOLDER = GetFOLDER(m_strDEST);
			SetDlgItemTextA( m_hWnd, IDC_EDIT_DEST, m_strDEST);
		}
		return TRUE;

	case IDC_BUTTON_HEADER	:
		if( PickFILE( m_hWnd, TRUE, "TClient header file (*.h)\0*.h\0", "h", "TClientID", m_strDESTFOLDER, m_strHEADER) )
			SetDlgItemTextA( m_hWnd, IDC_EDIT_HEADER, m_strHEADER);
		return TRUE;

	case ID_COMPILE			:
		CompileTIF( m_strSRC, m_strDEST);
		EndDialog( m_hWnd, IDOK);
		return TRUE;

	case ID_DECOMPILE		:
		Decompile();
		return TRUE;

	case IDOK				:
	case IDCANCEL			:
		EndDialog( m_hWnd, wID);
		return TRUE;
	}

	return FALSE;
}

// ----- v2 .tif writer ----------------------------------------------------------------------------------
// The UI copies the full icon list into every slot (the 2141-icon item list ~320 times), so a plain (v1)
// .tif is ~99% duplicates. v2, read by TCMLParser::Load (Lib/Own/TCML):
//   i32 TCML_TIF_V2_MAGIC (-2)
//   i32 sharedCount, then per list: i32 childCount + childCount nodes (v1 node format)
//   i32 frameCount, then the frames -- an image list whose child count is < 0 uses shared list (-count-1)
//   fonts (unchanged)
// Only image lists whose children occur 2+ times are shared (same rule as Tools/TifDedupe).

static void AppendHEADER( std::string& strOUT, LP_COMPDESC pCOMP)	// node bytes before its child count
{
	strOUT.append( (const char *) &pCOMP->id, sizeof(DWORD));
	strOUT.append( (const char *) &pCOMP->type, sizeof(BYTE));

	strOUT.append( (const char *) pCOMP->menu, TCML_MENU_COUNT * sizeof(DWORD));
	strOUT.append( (const char *) pCOMP->images, 2 * sizeof(DWORD));
	strOUT.append( (const char *) &pCOMP->tipface, sizeof(DWORD));
	strOUT.append( (const char *) &pCOMP->face, sizeof(DWORD));
	strOUT.append( (const char *) &pCOMP->style, sizeof(DWORD));
	strOUT.append( (const char *) &pCOMP->color, sizeof(DWORD));
	strOUT.append( (const char *) &pCOMP->sound, sizeof(DWORD));

	strOUT.append( (const char *) &pCOMP->hmargine, sizeof(int));
	strOUT.append( (const char *) &pCOMP->vmargine, sizeof(int));
	strOUT.append( (const char *) &pCOMP->x, sizeof(int));
	strOUT.append( (const char *) &pCOMP->y, sizeof(int));
	strOUT.append( (const char *) &pCOMP->width, sizeof(int));
	strOUT.append( (const char *) &pCOMP->height, sizeof(int));

	strOUT.append( (const char *) &pCOMP->display, sizeof(BYTE));
	strOUT.append( (const char *) &pCOMP->align, sizeof(BYTE));
	strOUT.append( (const char *) &pCOMP->ex, sizeof(TSATR));

	int nCount = INT(strlen(pCOMP->tooltip));
	strOUT.append( (const char *) &nCount, sizeof(int));
	strOUT.append( pCOMP->tooltip, nCount);

	nCount = INT(strlen(pCOMP->text));
	strOUT.append( (const char *) &nCount, sizeof(int));
	strOUT.append( pCOMP->text, nCount);
}

static void AppendINT( std::string& strOUT, int nValue)
{
	strOUT.append( (const char *) &nValue, sizeof(int));
}

static int CountCHILD( LP_COMPDESC pCHILD)
{
	int nCount = 0;

	for( ; pCHILD; pCHILD = pCHILD->next)
		nCount++;

	return nCount;
}

static void AppendFRAMEV1( std::string& strOUT, LP_COMPDESC pCOMP)	// node + whole subtree, plain layout
{
	AppendHEADER( strOUT, pCOMP);
	AppendINT( strOUT, CountCHILD(pCOMP->child));

	for( LP_COMPDESC pCHILD = pCOMP->child; pCHILD; pCHILD = pCHILD->next)
		AppendFRAMEV1( strOUT, pCHILD);
}

static std::string ChildBLOB( LP_COMPDESC pCOMP)						// the node's children, plain layout
{
	std::string strBLOB;

	for( LP_COMPDESC pCHILD = pCOMP->child; pCHILD; pCHILD = pCHILD->next)
		AppendFRAMEV1( strBLOB, pCHILD);

	return strBLOB;
}

static BYTE IsShareCandidate( LP_COMPDESC pCOMP)
{
	return pCOMP->type == TCML_TYPE_IMAGELIST && pCOMP->child ? TRUE : FALSE;
}

static void CountSHARED( LP_COMPDESC pCOMP, std::map<std::string, int>& mapCOUNT)
{
	if(IsShareCandidate(pCOMP))
		mapCOUNT[ChildBLOB(pCOMP)]++;

	for( LP_COMPDESC pCHILD = pCOMP->child; pCHILD; pCHILD = pCHILD->next)
		CountSHARED( pCHILD, mapCOUNT);
}

struct TSHAREDTABLE
{
	std::map<std::string, int> m_mapCOUNT;			// children blob -> occurrences
	std::map<std::string, int> m_mapINDEX;			// children blob -> shared index
	std::vector<const std::string *> m_vBLOB;		// shared index -> blob (keys of m_mapINDEX)
	std::vector<int> m_vCOUNT;						// shared index -> child count
};

static void AppendFRAMEV2( std::string& strOUT, LP_COMPDESC pCOMP, TSHAREDTABLE& vTABLE)
{
	AppendHEADER( strOUT, pCOMP);

	if(IsShareCandidate(pCOMP))
	{
		std::string strBLOB = ChildBLOB(pCOMP);

		if( vTABLE.m_mapCOUNT[strBLOB] >= 2 )
		{
			std::map<std::string, int>::iterator itINDEX = vTABLE.m_mapINDEX.find(strBLOB);

			if( itINDEX == vTABLE.m_mapINDEX.end() )
			{
				itINDEX = vTABLE.m_mapINDEX.insert(std::make_pair( strBLOB, INT(vTABLE.m_vBLOB.size()))).first;
				vTABLE.m_vBLOB.push_back(&itINDEX->first);
				vTABLE.m_vCOUNT.push_back(CountCHILD(pCOMP->child));
			}

			AppendINT( strOUT, -(itINDEX->second + 1));
			return;
		}
	}

	AppendINT( strOUT, CountCHILD(pCOMP->child));

	for( LP_COMPDESC pCHILD = pCOMP->child; pCHILD; pCHILD = pCHILD->next)
		AppendFRAMEV2( strOUT, pCHILD, vTABLE);
}

BOOL CTCMLParserDlg::CompileTIF( LPCSTR szSRC, LPCSTR szDEST)
{
	CFile vDEST( szDEST, CFile::modeCreate | CFile::modeWrite | CFile::typeBinary);
	TCMLParser vTParser;

	COMP_MAP::iterator itCOMP;
	FONT_MAP::iterator itFONT;

	int nret = vTParser.Parse((char *) szSRC);
	if (nret != 0)
	{
		CString strFMT;
		strFMT.Format("Error :%d",
			nret);

		Message(strFMT);
	}

	// pass 1: how often each image list's children occur
	TSHAREDTABLE vTABLE;
	for (itCOMP = vTParser.m_Comps.begin(); itCOMP != vTParser.m_Comps.end(); itCOMP++)
		CountSHARED( (*itCOMP).second, vTABLE.m_mapCOUNT);

	// pass 2: frames, collecting the shared lists on first use
	std::string strBODY;
	for (itCOMP = vTParser.m_Comps.begin(); itCOMP != vTParser.m_Comps.end(); itCOMP++)
		AppendFRAMEV2( strBODY, (*itCOMP).second, vTABLE);

	std::string strHEAD;
	AppendINT( strHEAD, TCML_TIF_V2_MAGIC);
	AppendINT( strHEAD, INT(vTABLE.m_vBLOB.size()));
	vDEST.Write( strHEAD.data(), UINT(strHEAD.size()));

	for( size_t i=0; i<vTABLE.m_vBLOB.size(); i++)
	{
		int nCount = vTABLE.m_vCOUNT[i];

		vDEST.Write( &nCount, sizeof(int));
		vDEST.Write( vTABLE.m_vBLOB[i]->data(), UINT(vTABLE.m_vBLOB[i]->size()));
	}

	int nCount = INT(vTParser.m_Comps.size());
	vDEST.Write(&nCount, sizeof(int));
	vDEST.Write( strBODY.data(), UINT(strBODY.size()));

	nCount = INT(vTParser.m_Fonts.size());
	vDEST.Write(&nCount, sizeof(int));

	for (itFONT = vTParser.m_Fonts.begin(); itFONT != vTParser.m_Fonts.end(); itFONT++)
		vDEST.Write((*itFONT).second, TCML_TIF_FONT_SIZE);

	return nret == 0;
}

BOOL CTCMLParserDlg::Decompile()
{
	LoadHeaders();
	return LoadFrames();
}

void CTCMLParserDlg::LoadHeaders()
{
	FILE *pFILE = fopen(m_strHEADER, "rb");
	char buffer[100];


	if (pFILE == NULL) {
		Message("Can't open the header (symbols will be UNKNOWN_*)");
		return;
	}
	else
	{
		while (!feof(pFILE))
		{
			if (fgets(buffer, 100, pFILE) == NULL) { break; }

			CString line(buffer);
			line.Replace('\t', ' ');
			int startID = line.Find(' ', 0);
			if (startID == -1) { continue; }
			int endID = line.Find(' ', startID + 1);
			if (endID == -1) { continue; }

			int startValue = line.Find('(', 0);
			if (startValue == -1) { continue; }
			int endValue = line.Find(')', startValue + 1);
			if (endValue == -1) { continue; }

			string ID_Line((LPCTSTR)line.Mid(startID + 1, endID - startID - 1));
			string VALUE_Line((LPCTSTR)line.Mid(startValue + 1, endValue - startValue - 1));

			defineValues.Add(ID_Line, VALUE_Line);
		}
		fclose(pFILE);
	}
}

BOOL CTCMLParserDlg::LoadFrames()
{
	FILE *pFILE = fopen(m_strDEST, "rb");
	int nCount = 0;

	if (pFILE == NULL)
	{
		Message("Can't open the .tif file");
		return FALSE;
	}

	fread(&nCount, sizeof(int), 1, pFILE);

	// v2: remember where each shared child list lives; ConvertFrame expands references in place
	m_vSHAREDPOS.clear();
	m_vSHAREDCOUNT.clear();
	if (nCount == TCML_TIF_V2_MAGIC)
	{
		int nSHARED = 0;
		fread(&nSHARED, sizeof(int), 1, pFILE);

		for (int i = 0; i < nSHARED; i++)
		{
			int nKIDS = 0;
			fread(&nKIDS, sizeof(int), 1, pFILE);

			m_vSHAREDCOUNT.push_back(nKIDS);
			m_vSHAREDPOS.push_back(ftell(pFILE));

			for (int k = 0; k < nKIDS; k++)
				SkipFRAME(pFILE);
		}

		fread(&nCount, sizeof(int), 1, pFILE);
	}


	// Create text file for append
	CFile finalTSC("DECOMPILED_FRAMES.tsc", CFile::modeCreate | CFile::modeWrite | CFile::typeText);
	finalTSC.Close();


	for (int i = 0; i < nCount; i++) {
		Node node = ConvertFrame(pFILE, true, 0);


		CString formattedFrame = node.GetAllString();
		CFile finalTSC("DECOMPILED_FRAMES.tsc", CFile::modeNoTruncate | CFile::modeWrite | CFile::typeText);
		finalTSC.SeekToEnd();

		finalTSC.Write(formattedFrame, formattedFrame.GetLength());
		finalTSC.Close();
	}


	CFile finalFonts("DECOMPILED_FONTS.tsc", CFile::modeCreate | CFile::modeWrite | CFile::typeText);
	finalFonts.Close();

	fread(&nCount, sizeof(int), 1, pFILE);
	for (int i = 0; i < nCount; i++)
	{
		LP_TCML_LOGFONT pFONT = new TCML_LOGFONT();

		fread(pFONT, TCML_TIF_FONT_SIZE, 1, pFILE);

		CString ID_Formatted = defineValues.FindWithCriteria(pFONT->tlfId, "ID_FONT", "UNKNOWN_ID_FONT");

		CString formattedFont;
		formattedFont.Format("\t<FONT ID=\"%s\" FACENAME=\"%s\" WIDTH=%d HEIGHT=%d ESCAPEMENT=%d ORIENTATION=%d WEIGHT=%d ITALIC=%d UNDERLINE=%d STRIKEOUT=%d CHARSET=%d OUTPRECISION=%d CLIPPRECISION=%d QUALITY=%d PITCHANDFAMILY=%d FACECLR=%u>\n",
			(LPCTSTR)ID_Formatted, pFONT->tlfFaceName, pFONT->tlfWidth, pFONT->tlfHeight - 3, pFONT->tlfEscapement, pFONT->tlfOrientation, pFONT->tlfWeight, pFONT->tlfItalic, pFONT->tlfUnderline,
			pFONT->tlfStrikeOut, pFONT->tlfCharSet, pFONT->tlfOutPrecision, pFONT->tlfClipPrecision, pFONT->tlfQuality, pFONT->tlfPitchAndFamily, pFONT->tlfColor
		);

		CFile finalFonts("DECOMPILED_FONTS.tsc", CFile::modeNoTruncate | CFile::modeWrite | CFile::typeText);
		finalFonts.SeekToEnd();
		finalFonts.Write(formattedFont, formattedFont.GetLength());
		finalFonts.Close();
	}

	fclose(pFILE);

	CString allDefines = defineValues.GetAllDefines();
	CFile finalDefines("DECOMPILED_DEFINES.tsc", CFile::modeCreate | CFile::modeWrite | CFile::typeText);
	finalDefines.Write(allDefines, allDefines.GetLength());
	finalDefines.Close();

	Message("Decompile ENDED !");
	return TRUE;
}

Node CTCMLParserDlg::ConvertFrame(FILE *pFILE, bool isFrame, int level)
{
	FRAMEDESC vFRAME;
	LP_FRAMEDESC pFRAME = &vFRAME;
	char pBUF[MAX_TCML_SYMBOL];
	int nCount = 0;

	fread(&pFRAME->m_vCOMP.m_dwID, sizeof(DWORD), 1, pFILE);
	fread(&pFRAME->m_vCOMP.m_bType, sizeof(BYTE), 1, pFILE);

	fread(&pFRAME->m_vCOMP.m_vMENU, sizeof(DWORD), TCML_MENU_COUNT, pFILE);
	fread(&pFRAME->m_vCOMP.m_vImageID, sizeof(DWORD), 2, pFILE);
	fread(&pFRAME->m_vCOMP.m_dwTooltipID, sizeof(DWORD), 1, pFILE);
	fread(&pFRAME->m_vCOMP.m_dwFontID, sizeof(DWORD), 1, pFILE);
	fread(&pFRAME->m_vCOMP.m_dwStyle, sizeof(DWORD), 1, pFILE);
	fread(&pFRAME->m_vCOMP.m_dwCOLOR, sizeof(DWORD), 1, pFILE);
	fread(&pFRAME->m_vCOMP.m_dwSND, sizeof(DWORD), 1, pFILE);

	fread(&pFRAME->m_vCOMP.m_nMargineH, sizeof(int), 1, pFILE);
	fread(&pFRAME->m_vCOMP.m_nMargineV, sizeof(int), 1, pFILE);
	fread(&pFRAME->m_vCOMP.m_nPosX, sizeof(int), 1, pFILE);
	fread(&pFRAME->m_vCOMP.m_nPosY, sizeof(int), 1, pFILE);
	fread(&pFRAME->m_vCOMP.m_nWidth, sizeof(int), 1, pFILE);
	fread(&pFRAME->m_vCOMP.m_nHeight, sizeof(int), 1, pFILE);

	fread(&pFRAME->m_vCOMP.m_bDisplay, sizeof(BYTE), 1, pFILE);
	fread(&pFRAME->m_vCOMP.m_bAlign, sizeof(BYTE), 1, pFILE);
	fread(&pFRAME->m_vCOMP.m_vEX, sizeof(TSATR), 1, pFILE);

	fread(&nCount, sizeof(int), 1, pFILE);
	if (nCount > 0)
	{
		fread(pBUF, sizeof(char), nCount, pFILE);
		pBUF[nCount] = '\0';
		pFRAME->m_vCOMP.m_strTooltip.Format("%s", pBUF);
	}

	fread(&nCount, sizeof(int), 1, pFILE);
	if (nCount > 0)
	{
		fread(pBUF, sizeof(char), nCount, pFILE);
		pBUF[nCount] = '\0';
		pFRAME->m_vCOMP.m_strText.Format("%s", pBUF);
	}

	fread(&nCount, sizeof(int), 1, pFILE);
	Node node = Node::FromFrameDesc(pFRAME->m_vCOMP, &defineValues, level);

	level++;

	if (nCount < 0)
	{
		// v2: shared child list -- decompile it here, at this node's depth
		size_t nIndex = size_t(-(nCount + 1));

		if (nIndex < m_vSHAREDPOS.size())
		{
			long lRETURN = ftell(pFILE);
			fseek(pFILE, m_vSHAREDPOS[nIndex], SEEK_SET);

			for (int i = 0; i < m_vSHAREDCOUNT[nIndex]; i++)
				node.AddChild(ConvertFrame(pFILE, false, level));

			fseek(pFILE, lRETURN, SEEK_SET);
		}

		return node;
	}

	for (int i = 0; i < nCount; i++)
	{
		node.AddChild(ConvertFrame(pFILE, false, level));
	}

	return node;
}

// Skip one node + its subtree (v2 decompile: step over the shared-list table)
void CTCMLParserDlg::SkipFRAME(FILE *pFILE)
{
	const long lFIXED = sizeof(DWORD) + sizeof(BYTE) +
		(TCML_MENU_COUNT + 2 + 5) * sizeof(DWORD) +		// menu, images, tooltip/font/style/color/snd
		6 * sizeof(int) + 2 * sizeof(BYTE) +				// margins, pos/size, display/align
		sizeof(TSATR);
	int nCount = 0;

	fseek(pFILE, lFIXED, SEEK_CUR);

	fread(&nCount, sizeof(int), 1, pFILE);				// tooltip
	if (nCount > 0) fseek(pFILE, nCount, SEEK_CUR);

	fread(&nCount, sizeof(int), 1, pFILE);				// text
	if (nCount > 0) fseek(pFILE, nCount, SEEK_CUR);

	fread(&nCount, sizeof(int), 1, pFILE);				// children (< 0 = shared reference, nothing inline)
	for (int i = 0; i < nCount; i++)
		SkipFRAME(pFILE);
}
