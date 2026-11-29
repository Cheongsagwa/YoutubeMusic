<img src="docs/icon.png" width="72" alt="" />

# YouTube Music for Windows

Windows 용 YouTube Music 데스크톱 클라이언트. WinUI 3 로 만든 네이티브 앱이에요.

<img src="docs/home.png" width="860" alt="" />

## 설치

[YouTubeMusicSetup.exe](https://github.com/Cheongsagwa/YoutubeMusic/releases/latest/download/YouTubeMusicSetup.exe) 를 받아 실행하세요. 관리자 권한은 필요 없어요.

설치 뒤에는 앱이 새 버전을 받아 두었다가 종료할 때 업데이트해요.
제거는 Windows 설정 > 앱에서 할 수 있어요.

요구 사항: Windows 10 1809 이상, x64

## 기능

- 실시간 가사
- 음량 평준화
- 미니 플레이어, 작업 표시줄 재생 버튼, 트레이 메뉴
- 오프라인 저장
- 이어 듣기, 취침 타이머, 재생 속도, 출력 장치 선택

## 빌드

.NET 8 SDK 가 필요해요.

```powershell
.\build-installer.ps1
```

결과물은 `dist\YouTubeMusicSetup.exe` 에 생겨요.

## 고지 사항

- 이 프로젝트는 비공식 클라이언트이며 Google LLC 또는 YouTube 와 제휴하거나 승인, 후원을 받지 않았습니다.
- YouTube, YouTube Music 및 관련 로고는 Google LLC 의 상표입니다. 이 프로젝트에서의 사용은 식별 목적에 한합니다.
- 이 앱은 어떠한 음원이나 영상도 호스팅, 저장, 배포하지 않습니다. 모든 콘텐츠는 사용자의 계정으로 YouTube 에서 직접 받아 옵니다.
- 로그인 정보는 사용자의 PC 에만 저장되며 개발자에게 전송되지 않습니다.
- 이 앱의 사용은 YouTube 서비스 약관의 적용을 받으며, 약관 준수 책임은 사용자에게 있습니다. 오프라인 저장 등 일부 기능은 개인적인 용도로만 사용하세요.
- 이 소프트웨어는 "있는 그대로" 제공되며, 명시적이든 묵시적이든 어떠한 보증도 하지 않습니다. 사용으로 인해 발생하는 계정 제한, 데이터 손실 등 모든 손해에 대해 개발자는 책임을 지지 않습니다.
- 권리자의 요청이 있으면 해당 내용을 확인 후 조치합니다. 문의는 GitHub Issues 로 해 주세요.
