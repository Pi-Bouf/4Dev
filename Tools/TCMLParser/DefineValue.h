#pragma once

#include <string>

class DefineValue
{
public:
	DefineValue(string name, string hex);
	int getRealValue() const;
	const CString& getName() const;
	string getHex();

private:
	CString name;
	string hex;
	int realValue;
};

