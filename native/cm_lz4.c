/* LZ4 block decoder for the rebuild's LZ4 XNBs (flag 0x40, written on the PC by xnbtex --lz4), written from the public
 * LZ4 block format description (github.com/lz4/lz4, doc/lz4_Block_format.md). Every read and write is bounds-checked:
 * returns the number of bytes written (must equal dst_len) or -1 on malformed input. Called from FNA's ContentManager. */
#include <stdint.h>
#include <string.h>

int cm_lz4_decode(const uint8_t *src, int src_len, uint8_t *dst, int dst_len)
{
	const uint8_t *ip = src, *iend = src + src_len;
	uint8_t *op = dst, *oend = dst + dst_len;
	while (ip < iend) {
		unsigned token = *ip++;
		size_t lit = token >> 4;
		if (lit == 15) {
			unsigned b;
			do { if (ip >= iend) return -1; b = *ip++; lit += b; } while (b == 255);
		}
		if ((size_t) (iend - ip) < lit || (size_t) (oend - op) < lit) return -1;
		memcpy(op, ip, lit);
		op += lit; ip += lit;
		if (ip >= iend) break;                       /* the last sequence has literals only */
		if (iend - ip < 2) return -1;
		size_t off = ip[0] | (ip[1] << 8);
		ip += 2;
		if (off == 0 || off > (size_t) (op - dst)) return -1;
		size_t len = (token & 15);
		if (len == 15) {
			unsigned b;
			do { if (ip >= iend) return -1; b = *ip++; len += b; } while (b == 255);
		}
		len += 4;
		if ((size_t) (oend - op) < len) return -1;
		const uint8_t *m = op - off;
		if (off >= len) { memcpy(op, m, len); op += len; }
		else { while (len--) *op++ = *m++; }        /* overlapping: byte by byte repeats the pattern */
	}
	return (int) (op - dst);
}
