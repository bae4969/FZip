# FZip

광고·업데이트 강요·백그라운드 상주 서비스 없는 Windows 11용 **단일 exe 포터블 압축 프로그램**.

## 주요 기능
- **단일 `FZip.exe` 포터블** (`.NET 10` Self-Contained SingleFile — 런타임 미설치 PC에서도 바로 실행)
- **알아서 풀기 (Smart Extract)**: 단일 루트 항목이면 현재 폴더에, 다중 항목이면 압축파일명 하위폴더에 자동 해제
- **한글/일본어 파일명 깨짐 방지**: ZIP Central Directory 바이트를 직접 분석해 `UTF-8 / CP949 / Shift-JIS` 자동 판별
- **GUI 아카이브 뷰어**: 내부 탐색, 검색, 부분 해제, 내부 파일 더블클릭 바로 실행, 암호 보호 아카이브 지원
- **압축 생성 창**: ZIP / 7z 포맷, 압축 수준(0~9), 암호 + 7z 파일명 암호화(`-mhe=on`), 분할 압축 프리셋 및 직접 입력
- **파일 충돌 처리 창**: 덮어쓰기 / 건너뛰기 / 이름 변경(`파일 (2).ext`) + 이후 모든 항목에 동일 적용
- **탐색기 ↔ 앱 양방향 드래그앤드롭**
- **Windows 통합**:
  - 사용자 영역(`HKCU`) 확장자 자동 연결 + Windows 기본 앱 설정 바로 열기
  - **Windows 11 신형 우클릭 메뉴** (`IExplorerCommand` + Sparse MSIX) + 구형 우클릭 메뉴(`Shift+F10`) 동시 지원
- **다크/라이트 테마 & 한국어/영어 UI** (`design.onulkit.com` Win11 Fluent 토큰 적용)

## 라이선스 (회사/상업적 내부 사용 가능)
- **FZip 본체**: MIT (`LICENSE`)
- **7-Zip 엔진 (`7z.exe`, `7z.dll`)**: GNU LGPL v2.1 + unRAR 해제 전용 조항 (`THIRD-PARTY-LICENSES.md`)
  - 런타임에 `%LocalAppData%\FZip\engine\`에 별도 교체 가능한 바이너리로 추출·호출됩니다.

## 빌드 방법
```powershell
powershell -ExecutionPolicy Bypass -File .\build_release.ps1
```
결과물: `dist\FZip.exe`
