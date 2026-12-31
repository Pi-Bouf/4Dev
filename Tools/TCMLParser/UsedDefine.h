#pragma once
class UsedDefine
{
public:
	UsedDefine(CString name, DWORD realValue);
	CString formattedDefine();
	bool operator==(const UsedDefine& u1) const;
	~UsedDefine();

private:
	CString name;
	DWORD realValue;
};

