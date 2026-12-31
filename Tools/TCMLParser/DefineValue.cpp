#include "stdafx.h"
#include "DefineValue.h"

DefineValue::DefineValue(string name, string hex)
{
	this->name = CString(name.c_str());
	this->hex = hex;
	this->realValue = std::stoi(this->hex, 0, 16);
}

int DefineValue::getRealValue() const
{
	return this->realValue;
}

const CString& DefineValue::getName() const
{
	return this->name;
}

string DefineValue::getHex()
{
	return this->hex;
}
