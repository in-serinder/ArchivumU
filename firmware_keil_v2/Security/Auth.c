#include "Auth.h"
#include "BuildCfg.h"

#if ARCHU_KEEP_UNUSED_API
/* 说明：本文件的接口目前没有任何调用者（鉴权摘要实际由 ConfigMgr + FeatTag 完成）。
 * 为了不给 17KB Flash 和 pdata 增加负担，默认不编译。
 * 注意 slat 的初始化串"ArchivumU1234567"共 16 字符，加上结尾 '\0' 需要 17 字节，
 * 而数组只声明了 16 字节，末尾的 '\0' 会被截断——真要启用请把长度改成 17。 */
const  char xdata slat[17] = "ArchivumU1234567";
char idata auth_key[32] = {0};

char * Auth_GenerateKey(char *password) {
  //盐+密码
  uint8_t i;
  FeatTag_Checksum(password, 16, auth_key);
  for (i = 15; i < 32; i++) {
    auth_key[i] = auth_key[i] | slat[i];
  }
  return auth_key;
}
#endif /* ARCHU_KEEP_UNUSED_API */
