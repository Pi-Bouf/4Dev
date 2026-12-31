#include "stdafx.h"
#include "UsedDefine.h"


UsedDefine::UsedDefine(CString name, DWORD realValue)
{
	this->name = name;
	this->realValue = realValue;
}

CString UsedDefine::formattedDefine()
{
	CString result;
	result.Format("\t<DEFINE %s = %d>", (LPCTSTR)this->name, this->realValue);

	return result;
}

bool UsedDefine::operator==(const UsedDefine& u1) const {
	return this->realValue == u1.realValue && this->name == u1.name;
}

UsedDefine::~UsedDefine()
{
}
