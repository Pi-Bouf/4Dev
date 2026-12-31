#pragma once

// Diagnostics: a sampling profiler of the render thread. While it runs, a thread of its own
// stops the render thread about every millisecond, walks its stack and keeps the return
// addresses; at the end they go to %TEMP%\tclient-prof.txt, one sample a line, as
// "module+offset" (the client's own addresses are offsets in TClient.exe, for the symbolizer).
// Nothing is allocated while the render thread is stopped: it may hold the heap lock.

// It walks x64 stacks with the Windows unwinder: elsewhere TSamplerStart does nothing.
#ifdef _WIN64

#include <mmsystem.h>

#define TSAMPLER_DEPTH		48

struct TSAMPLER
{
	HANDLE m_hTarget;
	HANDLE m_hWorker;
	DWORD64 *m_pBUF;
	size_t m_nCapacity;
	size_t m_nUsed;
	DWORD m_dwSeconds;
	volatile LONG m_bBusy;
};

inline TSAMPLER& TSamplerState()
{
	static TSAMPLER s_vSAMPLER = {};
	return s_vSAMPLER;
}

inline void TSamplerWrite( TSAMPLER& v)
{
	char vPATH[MAX_PATH];
	char vFILE[MAX_PATH];

	GetTempPathA( MAX_PATH, vPATH);
	sprintf_s( vFILE, "%stclient-prof.txt", vPATH);

	FILE *pFILE = NULL;
	if( fopen_s( &pFILE, vFILE, "wt") || !pFILE )
		return;

	DWORD64 qwBase = (DWORD64) GetModuleHandleA(NULL);
	size_t nPos = 0;

	while( nPos < v.m_nUsed )
	{
		size_t nDepth = size_t(v.m_pBUF[nPos++]);

		for( size_t i=0; i<nDepth && nPos < v.m_nUsed; i++, nPos++)
		{
			DWORD64 qwAddr = v.m_pBUF[nPos];
			HMODULE hModule = NULL;

			if( GetModuleHandleExA( GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
				(LPCSTR) qwAddr, &hModule) && hModule )
			{
				if( (DWORD64) hModule == qwBase )
					fprintf( pFILE, "%s0x%llx", i ? " " : "", qwAddr - qwBase);
				else
				{
					char vNAME[MAX_PATH] = "?";
					char *pNAME = vNAME;

					if( GetModuleFileNameA( hModule, vNAME, MAX_PATH) )
					{
						char *pSLASH = strrchr( vNAME, '\\');
						pNAME = pSLASH ? pSLASH + 1 : vNAME;
					}
					fprintf( pFILE, "%s%s+0x%llx", i ? " " : "", pNAME, qwAddr - (DWORD64) hModule);
				}
			}
			else
				fprintf( pFILE, "%s?0x%llx", i ? " " : "", qwAddr);
		}

		fprintf( pFILE, "\n");
	}

	fclose(pFILE);
}

inline DWORD WINAPI TSamplerThread( LPVOID pParam)
{
	TSAMPLER& v = TSamplerState();
	DWORD dwEnd = GetTickCount() + v.m_dwSeconds * 1000;

	timeBeginPeriod(1);
	while( GetTickCount() < dwEnd && v.m_nUsed + TSAMPLER_DEPTH + 1 < v.m_nCapacity )
	{
		Sleep(1);

		if( SuspendThread(v.m_hTarget) == (DWORD) -1 )
			break;

		CONTEXT vCTX;
		vCTX.ContextFlags = CONTEXT_FULL;

		if(GetThreadContext( v.m_hTarget, &vCTX))
		{
			size_t nHead = v.m_nUsed++;
			size_t nDepth = 0;

			while( nDepth < TSAMPLER_DEPTH && vCTX.Rip )
			{
				v.m_pBUF[v.m_nUsed++] = vCTX.Rip;
				nDepth++;

				DWORD64 qwImage = 0;
				PRUNTIME_FUNCTION pFUNC = RtlLookupFunctionEntry( vCTX.Rip, &qwImage, NULL);

				if(pFUNC)
				{
					PVOID pHandler = NULL;
					DWORD64 qwFrame = 0;

					RtlVirtualUnwind( UNW_FLAG_NHANDLER, qwImage, vCTX.Rip, pFUNC, &vCTX, &pHandler, &qwFrame, NULL);
				}
				else
				{
					// A leaf function: the return address is on top of the stack
					vCTX.Rip = *(DWORD64 *) vCTX.Rsp;
					vCTX.Rsp += 8;
				}
			}

			v.m_pBUF[nHead] = nDepth;
		}

		ResumeThread(v.m_hTarget);
	}
	timeEndPeriod(1);

	TSamplerWrite(v);

	delete[] v.m_pBUF;
	v.m_pBUF = NULL;
	CloseHandle(v.m_hTarget);
	v.m_hTarget = NULL;
	InterlockedExchange( &v.m_bBusy, FALSE);

	return 0;
}

// Starts sampling the calling thread for dwSeconds, unless a run is still going.
inline void TSamplerStart( DWORD dwSeconds)
{
	TSAMPLER& v = TSamplerState();

	if(InterlockedCompareExchange( &v.m_bBusy, TRUE, FALSE))
		return;

	if(v.m_hWorker)
	{
		CloseHandle(v.m_hWorker);
		v.m_hWorker = NULL;
	}

	DuplicateHandle( GetCurrentProcess(), GetCurrentThread(), GetCurrentProcess(), &v.m_hTarget,
		THREAD_SUSPEND_RESUME | THREAD_GET_CONTEXT | THREAD_QUERY_INFORMATION, FALSE, 0);

	v.m_dwSeconds = dwSeconds;
	v.m_nCapacity = size_t(dwSeconds) * 1100 * (TSAMPLER_DEPTH + 1);
	v.m_pBUF = new DWORD64[v.m_nCapacity];
	v.m_nUsed = 0;
	v.m_hWorker = CreateThread( NULL, 0, TSamplerThread, NULL, 0, NULL);

	if(!v.m_hWorker)
	{
		delete[] v.m_pBUF;
		v.m_pBUF = NULL;
		CloseHandle(v.m_hTarget);
		v.m_hTarget = NULL;
		InterlockedExchange( &v.m_bBusy, FALSE);
	}
}

#else

inline void TSamplerStart( DWORD) {}

#endif
