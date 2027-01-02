using Asp.Versioning;
using AuthServer.Api.V1.Dto;
using AuthServer.Api.V1.Dto.Users.Create;
using AuthServer.Api.V1.Dto.Users.EmailVerification;
using AuthServer.Api.V1.Dto.Users.Get;
using AuthServer.Api.V1.Dto.Users.PasswordReset;
using AuthServer.Api.V1.Dto.Users.Update;
using AuthServer.Database;
using AuthServer.Database.Models;
using AuthServer.Helpers;
using AuthServer.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace AuthServer.Api.V1.Controllers
{
    [ApiController]
    [ApiVersion(1)]
    [Route("v{version:apiVersion}/[controller]")]
    public class UsersController : ControllerBase
    {
        private readonly ILogger<UsersController> _logger;
        private readonly IConfiguration _configuration;
        private readonly AppDbContext _dbContext;
        private readonly IPasswordHasher<AppUser> _passwordHasher;
        private readonly IEmailService _emailService;
        private readonly ITokenService _tokenService;

        public UsersController(
            ILogger<UsersController> logger,
            IConfiguration configuration,
            AppDbContext dbContext,
            IPasswordHasher<AppUser> passwordHasher,
            IEmailService emailService,
            ITokenService tokenService
        )
        {
            _logger = logger;
            _configuration = configuration;
            _dbContext = dbContext;
            _passwordHasher = passwordHasher;
            _emailService = emailService;
            _tokenService = tokenService;
        }

        #region v1/users
        [HttpPost]
        [ProducesResponseType(typeof(CreateUserResponseBody), StatusCodes.Status200OK)]
        public async Task<IActionResult> CreateUser([FromBody] CreateUserRequestBody requestBody)
        {
            _logger.LogInformation("Request received at {@RequestPath}. RequestBody: {@RequestBody}.", Request.Path.Value, requestBody);

            // Check if username already taken 
            if (await IsUsernameTaken(requestBody.Username))
            {
                _logger.LogInformation("Problem StatusCode: {@StatusCode}. Detail: {@Detail}.", StatusCodes.Status400BadRequest, "Username not available.");
                return Problem(statusCode: StatusCodes.Status400BadRequest, detail: "Username not available.");
            }

            // Check if email already taken 
            if (await IsEmailTaken(requestBody.Email))
            {
                _logger.LogInformation("Problem StatusCode: {@StatusCode}. Detail: {@Detail}.", StatusCodes.Status400BadRequest, "Email not available.");
                return Problem(statusCode: StatusCodes.Status400BadRequest, detail: "Email not available.");
            }

            // Create user to store
            AppUser user = new()
            {
                Username = requestBody.Username.ToLower(),
                Email = requestBody.Email?.ToLower(),
                Note = requestBody.Note,
                IsEmailVerified = false,
            };
            user.PasswordHash = _passwordHasher.HashPassword(user, requestBody.Password);

            // Validate the user model
            TryValidateModel(user);
            if (!ModelState.IsValid)
            {
                _logger.LogInformation("Problem StatusCode: {@StatusCode}. Detail: {@Detail}.", StatusCodes.Status400BadRequest, Utils.GetModelErrors(ModelState));
                return Problem(statusCode: StatusCodes.Status400BadRequest, detail: Utils.GetModelErrors(ModelState));
            }

            // Save user to database
            _logger.LogDebug("Saving app user: {@AppUser}", user);
            await _dbContext.AppUsers.AddAsync(user);
            await _dbContext.SaveChangesAsync();

            // Start email verification
            if (!string.IsNullOrEmpty(user.Email))
            {
                await StartEmailVerification(user);
            }

            // Return success
            CreateUserResponseBody createUserResponseBody = new()
            {
                Id = user.Id,
                Username = user.Username,
                Email = user.Email,
                IsEmailVerified = user.IsEmailVerified,
                Note = user.Note,
            };
            _logger.LogInformation("Response body: {@ResponseBody}.", createUserResponseBody);
            return Ok(createUserResponseBody);
        }
        #endregion

        #region v1/users/me
        [Authorize]
        [HttpGet("me")]
        [ProducesResponseType(typeof(GetUserResponseBody), StatusCodes.Status200OK)]
        public async Task<IActionResult> GetUser()
        {
            _logger.LogInformation("Request received at {@RequestPath}.", Request.Path.Value);

            // Get the user
            string userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
            AppUser? user = await _dbContext.AppUsers.FindAsync(Guid.Parse(userId));
            if (user == null)
            {
                _logger.LogInformation("Problem StatusCode: {@StatusCode}. Detail: {@Detail}.", StatusCodes.Status400BadRequest, "User not found.");
                return Problem(statusCode: StatusCodes.Status400BadRequest, detail: "User not found.");
            }

            // Return success
            GetUserResponseBody getUserResponseBody = new()
            {
                Id = user.Id,
                Email = user.Email,
                Username = user.Username,
                IsEmailVerified = user.IsEmailVerified,
                Note = user.Note,
            };
            _logger.LogInformation("Response body: {@ResponseBody}.", getUserResponseBody);
            return Ok(getUserResponseBody);
        }

        [Authorize]
        [HttpPut("me")]
        [ProducesResponseType(typeof(UpdateUserResponseBody), StatusCodes.Status200OK)]
        public async Task<IActionResult> UpdateUser([FromBody] UpdateUserRequestBody requestBody)
        {
            _logger.LogInformation("Request received at {@RequestPath}. RequestBody: {@RequestBody}.", Request.Path.Value, requestBody);

            // Get the user
            string userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
            AppUser? user = await _dbContext.AppUsers.FindAsync(Guid.Parse(userId));
            if (user == null)
            {
                _logger.LogInformation("Problem StatusCode: {@StatusCode}. Detail: {@Detail}.", StatusCodes.Status400BadRequest, "User not found.");
                return Problem(statusCode: StatusCodes.Status400BadRequest, detail: "User not found.");
            }

            // Check if new username already taken
            bool isUsernameDifferent = !string.Equals(user.Username, requestBody.Username, StringComparison.OrdinalIgnoreCase);
            if (isUsernameDifferent)
            {
                if (await IsUsernameTaken(requestBody.Username))
                {
                    _logger.LogInformation("Problem StatusCode: {@StatusCode}. Detail: {@Detail}.", StatusCodes.Status400BadRequest, "Username not available.");
                    return Problem(statusCode: StatusCodes.Status400BadRequest, detail: "Username not available.");
                }
            }

            // Check if new email already taken
            bool isEmailDifferent = !string.Equals(user.Email, requestBody.Email, StringComparison.OrdinalIgnoreCase);
            if (isEmailDifferent)
            {
                if (await IsEmailTaken(requestBody.Email))
                {
                    _logger.LogInformation("Problem StatusCode: {@StatusCode}. Detail: {@Detail}.", StatusCodes.Status400BadRequest, "Email not available.");
                    return Problem(statusCode: StatusCodes.Status400BadRequest, detail: "Email not available.");
                }
            }

            // Modify the user
            user.Username = requestBody.Username.ToLower();
            user.Email = requestBody.Email?.ToLower();
            user.Note = requestBody.Note;

            // Validate the user model
            TryValidateModel(user);
            if (!ModelState.IsValid)
            {
                _logger.LogInformation("Problem StatusCode: {@StatusCode}. Detail: {@Detail}.", StatusCodes.Status400BadRequest, Utils.GetModelErrors(ModelState));
                return Problem(statusCode: StatusCodes.Status400BadRequest, detail: Utils.GetModelErrors(ModelState));
            }

            // Save changes to the database
            _logger.LogDebug("Saving updated app user: {@AppUser}.", user);
            await _dbContext.SaveChangesAsync();

            // Start email verification if the email changed
            if (isEmailDifferent)
            {
                // Set user email verification status to false
                user.IsEmailVerified = false;
                _logger.LogDebug("Saving user email verification status.");
                await _dbContext.SaveChangesAsync();

                if (!string.IsNullOrEmpty(user.Email))
                {
                    await StartEmailVerification(user);
                }
            }

            // Return success
            UpdateUserResponseBody updateUserResponseBody = new()
            {
                Id = user.Id,
                Username = user.Username,
                Email = user.Email,
                IsEmailVerified = user.IsEmailVerified,
                Note = user.Note,
            };
            _logger.LogInformation("Response body: {@ResponseBody}.", updateUserResponseBody);
            return Ok(updateUserResponseBody);
        }

        [Authorize]
        [HttpDelete("me")]
        [ProducesResponseType(typeof(MessageResponseBody), StatusCodes.Status200OK)]
        public async Task<IActionResult> DeleteUser()
        {
            _logger.LogInformation("Request received at {@RequestPath}.", Request.Path.Value);

            // Get the user
            string userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
            AppUser? user = await _dbContext.AppUsers.FindAsync(Guid.Parse(userId));
            if (user == null)
            {
                _logger.LogInformation("Problem StatusCode: {@StatusCode}. Detail: {@Detail}.", StatusCodes.Status400BadRequest, "User not found.");
                return Problem(statusCode: StatusCodes.Status400BadRequest, detail: "User not found.");
            }

            // Generate a new username for the deleted user
            string newUsername;
            do
            {
                newUsername = $"deleted_{DateTimeOffset.UtcNow.Ticks.ToString("x").ToLower()}";
            } while (await IsUsernameTaken(newUsername));
            user.Username = newUsername;

            // Remove the email
            user.Email = null;
            user.IsEmailVerified = false;

            // Delete the user
            _logger.LogDebug("Deleting app user: {@AppUser}.", user);
            _dbContext.AppUsers.Remove(user);
            await _dbContext.SaveChangesAsync();

            // Return success
            MessageResponseBody messageResponseBody = new()
            {
                Message = "User deleted."
            };
            _logger.LogInformation("Response body: {@ResponseBody}.", messageResponseBody);
            return Ok(messageResponseBody);
        }
        #endregion

        #region v1/users/me/password
        [Authorize]
        [HttpPut("me/password")]
        [ProducesResponseType(typeof(MessageResponseBody), StatusCodes.Status200OK)]
        public async Task<IActionResult> UpdatePassword([FromBody] UpdateUserPasswordRequestBody requestBody)
        {
            _logger.LogInformation("Request received at {@RequestPath}. RequestBody: {@RequestBody}.", Request.Path.Value, requestBody);

            // Get the user
            string userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
            AppUser? user = await _dbContext.AppUsers.FindAsync(Guid.Parse(userId));
            if (user == null)
            {
                _logger.LogInformation("Problem StatusCode: {@StatusCode}. Detail: {@Detail}.", StatusCodes.Status400BadRequest, "User not found.");
                return Problem(statusCode: StatusCodes.Status400BadRequest, detail: "User not found.");
            }

            // Verify old password is correct
            PasswordVerificationResult passwordVerificationResult = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, requestBody.CurrentPassword);
            if (passwordVerificationResult != PasswordVerificationResult.Success)
            {
                _logger.LogInformation("Problem StatusCode: {@StatusCode}. Detail: {@Detail}.", StatusCodes.Status401Unauthorized, "Invalid credentials.");
                return Problem(statusCode: StatusCodes.Status401Unauthorized, detail: "Invalid credentials.");
            }

            // Modify the user
            user.PasswordHash = _passwordHasher.HashPassword(user, requestBody.NewPassword);

            // Validate the user model
            TryValidateModel(user);
            if (!ModelState.IsValid)
            {
                _logger.LogInformation("Problem StatusCode: {@StatusCode}. Detail: {@Detail}.", StatusCodes.Status400BadRequest, Utils.GetModelErrors(ModelState));
                return Problem(statusCode: StatusCodes.Status400BadRequest, detail: Utils.GetModelErrors(ModelState));
            }

            // Save changes to the database
            _logger.LogDebug("Saving updated app user: {@AppUser}.", user);
            await _dbContext.SaveChangesAsync();

            // Log user out of their sessions
            await EndSessionsOfUser(user);

            // Return success
            MessageResponseBody messageResponseBody = new()
            {
                Message = "Password has been updated."
            };
            _logger.LogInformation("Response body: {@ResponseBody}.", messageResponseBody);
            return Ok(messageResponseBody);
        }
        #endregion

        #region v1/users/email-verification-request
        [Authorize]
        [HttpPost("email-verification-request")]
        [ProducesResponseType(typeof(MessageResponseBody), StatusCodes.Status200OK)]
        public async Task<IActionResult> EmailVerificationRequest()
        {
            _logger.LogInformation("Request received at {@RequestPath}.", Request.Path.Value);

            // Get the user
            string userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
            AppUser? user = await _dbContext.AppUsers.FindAsync(Guid.Parse(userId));
            if (user == null)
            {
                _logger.LogInformation("Problem StatusCode: {@StatusCode}. Detail: {@Detail}.", StatusCodes.Status400BadRequest, "User not found.");
                return Problem(statusCode: StatusCodes.Status400BadRequest, detail: "User not found.");
            }

            // Validate that user does not already have a verified email
            if (user.IsEmailVerified && !string.IsNullOrEmpty(user.Email))
            {
                _logger.LogInformation("Problem StatusCode: {@StatusCode}. Detail: {@Detail}.", StatusCodes.Status409Conflict, "Email already verified.");
                return Problem(statusCode: StatusCodes.Status409Conflict, detail: "Email already verified.");
            }

            // Validate user has an email to verify
            if (string.IsNullOrEmpty(user.Email))
            {
                _logger.LogInformation("Problem StatusCode: {@StatusCode}. Detail: {@Detail}.", StatusCodes.Status400BadRequest, "User has no email to verify.");
                return Problem(statusCode: StatusCodes.Status400BadRequest, detail: "User has no email to verify.");
            }

            // Validate that email is not taken
            if (await IsEmailTaken(user.Email))
            {
                _logger.LogInformation("Problem StatusCode: {@StatusCode}. Detail: {@Detail}.", StatusCodes.Status400BadRequest, "Email not available.");
                return Problem(statusCode: StatusCodes.Status400BadRequest, detail: "Email not available.");
            }

            // Begin email verification process
            await StartEmailVerification(user);

            // Return success
            MessageResponseBody messageResponseBody = new()
            {
                Message = "A verification token will be sent to your email."
            };
            _logger.LogInformation("Response body: {@ResponseBody}.", messageResponseBody);
            return Ok(messageResponseBody);
        }
        #endregion

        #region v1/users/email-verification
        [HttpPost("email-verification")]
        [ProducesResponseType(typeof(MessageResponseBody), StatusCodes.Status200OK)]
        public async Task<IActionResult> VerifyEmail([FromBody] EmailVerificationRequestBody requestBody)
        {
            _logger.LogInformation("Request received at {@RequestPath}. RequestBody: {@RequestBody}.", Request.Path.Value, requestBody);

            // Get the user of the passed in id
            AppUser? existingUser = await _dbContext.AppUsers.FirstOrDefaultAsync(x => x.Id.Equals(requestBody.Id));
            if (existingUser == null)
            {
                _logger.LogInformation("Problem StatusCode: {@StatusCode}. Detail: {@Detail}.", StatusCodes.Status401Unauthorized, "Invalid credentials.");
                return Problem(statusCode: StatusCodes.Status401Unauthorized, detail: "Invalid credentials.");
            }

            // Validate that the passed in email is not already verified for this user
            if (existingUser.IsEmailVerified && string.Equals(existingUser.Email, requestBody.Email, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogInformation("Problem StatusCode: {@StatusCode}. Detail: {@Detail}.", StatusCodes.Status400BadRequest, "Email already verified.");
                return Problem(statusCode: StatusCodes.Status409Conflict, detail: "Email already verified.");
            }

            // Validate that the email is not already verified on a different user
            if (await IsEmailTaken(requestBody.Email))
            {
                _logger.LogInformation("Problem StatusCode: {@StatusCode}. Detail: {@Detail}.", StatusCodes.Status400BadRequest, "Email not available.");
                return Problem(statusCode: StatusCodes.Status400BadRequest, detail: "Email not available.");
            }

            // Validate that the passed in email is still associated with the user
            if (!string.Equals(existingUser.Email, requestBody.Email, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogInformation("Problem StatusCode: {@StatusCode}. Detail: {@Detail}.", StatusCodes.Status401Unauthorized, "Invalid credentials.");
                return Problem(statusCode: StatusCodes.Status401Unauthorized, detail: "Invalid credentials.");
            }

            // Get list of unexpired email verification tokens that belong to the user and email being verified
            List<EmailVerificationToken> emailVerificationTokens = await _dbContext.EmailVerificationTokens
                .Where(x => DateTimeOffset.UtcNow < x.ExpiresAt && x.AppUser == existingUser && x.Email.ToLower() == requestBody.Email.ToLower())
                .ToListAsync();

            // Check if passed in token matches any of the token hashes 
            EmailVerificationToken? validEmailVerificationToken = emailVerificationTokens
                .Find(x => _tokenService.VerifyHashedToken(existingUser, x.TokenHash, requestBody.EmailVerificationToken.ToUpper()));
            if (validEmailVerificationToken == null)
            {
                _logger.LogInformation("Problem StatusCode: {@StatusCode}. Detail: {@Detail}.", StatusCodes.Status401Unauthorized, "Invalid credentials.");
                return Problem(statusCode: StatusCodes.Status401Unauthorized, detail: "Invalid credentials.");
            }

            // Set email verification status
            existingUser.IsEmailVerified = true;
            TryValidateModel(existingUser);
            if (!ModelState.IsValid)
            {
                _logger.LogInformation("Problem StatusCode: {@StatusCode}. Detail: {@Detail}.", StatusCodes.Status400BadRequest, Utils.GetModelErrors(ModelState));
                return Problem(statusCode: StatusCodes.Status400BadRequest, detail: Utils.GetModelErrors(ModelState));
            }
            await _dbContext.SaveChangesAsync();

            // Delete other email verification tokens
            _logger.LogDebug("Deleting other email verifications tokens.");
            List<EmailVerificationToken> otherEmailVerificationTokens = await _dbContext.EmailVerificationTokens
                .Where(x => x.AppUser == existingUser)
                .ToListAsync();
            _dbContext.EmailVerificationTokens.RemoveRange(otherEmailVerificationTokens);
            await _dbContext.SaveChangesAsync();

            // Return success
            MessageResponseBody messageResponseBody = new()
            {
                Message = "Email has been verified."
            };
            _logger.LogInformation("Response body: {@ResponseBody}.", messageResponseBody);
            return Ok(messageResponseBody);
        }
        #endregion

        #region v1/users/password-reset-request
        [HttpPost("password-reset-request")]
        [ProducesResponseType(typeof(MessageResponseBody), StatusCodes.Status200OK)]
        public async Task<IActionResult> StartPasswordReset([FromBody] StartPasswordResetRequestBody requestBody)
        {
            _logger.LogInformation("Request received at {@RequestPath}. RequestBody: {@RequestBody}.", Request.Path.Value, requestBody);

            try
            {
                await ProcessPasswordResetRequest(requestBody);
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Error occurred. Exception type: {ExceptionType} and exception message: {ExceptionMessage}.", exception.GetType(), exception.Message);
            }

            // Return a message whether or not the email was sent or not
            MessageResponseBody messageResponseBody = new()
            {
                Message = "A reset token will be sent to your email if it is verified with an account."
            };
            _logger.LogInformation("Response body: {@ResponseBody}.", messageResponseBody);
            return Ok(messageResponseBody);
        }
        #endregion

        #region v1/users/password-reset
        [HttpPost("password-reset")]
        [ProducesResponseType(typeof(MessageResponseBody), StatusCodes.Status200OK)]
        public async Task<IActionResult> ResetPassword([FromBody] PasswordResetRequestBody requestBody)
        {
            _logger.LogInformation("Request received at {@RequestPath}. RequestBody: {@RequestBody}.", Request.Path.Value, requestBody);

            // Get the user the email belongs to
            AppUser? existingUser = await _dbContext.AppUsers.FirstOrDefaultAsync(x => x.IsEmailVerified && x.Email == requestBody.Email.ToLower());
            if (existingUser == null)
            {
                _logger.LogInformation("Problem StatusCode: {@StatusCode}. Detail: {@Detail}.", StatusCodes.Status401Unauthorized, "Invalid credentials.");
                return Problem(statusCode: StatusCodes.Status401Unauthorized, detail: "Invalid credentials.");
            }

            // Get list of unexpired password reset tokens that belong to the user
            List<PasswordResetToken> passwordResetTokens = await _dbContext.PasswordResetTokens
                .Where(x => DateTimeOffset.UtcNow < x.ExpiresAt && x.AppUser == existingUser)
                .ToListAsync();

            // Check if passed in token matches any of the token hashes 
            PasswordResetToken? validPasswordResetToken = passwordResetTokens
                .Find(x => _tokenService.VerifyHashedToken(existingUser, x.TokenHash, requestBody.PasswordResetToken.ToUpper()));
            if (validPasswordResetToken == null)
            {
                _logger.LogInformation("Problem StatusCode: {@StatusCode}. Detail: {@Detail}.", StatusCodes.Status401Unauthorized, "Invalid credentials.");
                return Problem(statusCode: StatusCodes.Status401Unauthorized, detail: "Invalid credentials.");
            }

            // Set new password
            _logger.LogDebug("Deleting other password reset tokens.");
            existingUser.PasswordHash = _passwordHasher.HashPassword(existingUser, requestBody.NewPassword);
            TryValidateModel(existingUser);
            if (!ModelState.IsValid)
            {
                _logger.LogInformation("Problem StatusCode: {@StatusCode}. Detail: {@Detail}.", StatusCodes.Status400BadRequest, Utils.GetModelErrors(ModelState));
                return Problem(statusCode: StatusCodes.Status400BadRequest, detail: Utils.GetModelErrors(ModelState));
            }

            // Delete other password reset tokens
            List<PasswordResetToken> otherPasswordResetTokens = await _dbContext.PasswordResetTokens
                .Where(x => x.AppUser == existingUser)
                .ToListAsync();
            _logger.LogDebug("Deleting other password reset tokens.");
            _dbContext.PasswordResetTokens.RemoveRange(otherPasswordResetTokens);

            // Save changes
            _logger.LogDebug("Saving updated app user: {@AppUser}.", existingUser);
            await _dbContext.SaveChangesAsync();

            // Log user out of all existing sessions
            await EndSessionsOfUser(existingUser);

            // Return success
            MessageResponseBody messageResponseBody = new()
            {
                Message = "Password has been reset."
            };
            _logger.LogInformation("Response body: {@ResponseBody}.", messageResponseBody);
            return Ok(messageResponseBody);
        }
        #endregion

        #region private functions
        /// <summary>
        /// Processes a request to reset a password by sending the reset token email.
        /// </summary>
        /// <param name="requestBody"></param>
        /// <returns>True if an attempt to send the reset token email was made and false otherwise.</returns>
        private async Task<bool> ProcessPasswordResetRequest(StartPasswordResetRequestBody requestBody)
        {
            // Get the user the email belongs to
            AppUser? existingUser = await _dbContext.AppUsers.FirstOrDefaultAsync(x => x.IsEmailVerified && x.Email == requestBody.Email.ToLower());
            if (existingUser == null)
            {
                _logger.LogInformation("User not found.");
                return false;
            }

            // Generate the password reset token and its hash
            string token = _tokenService.GenerateToken();
            string tokenHash = _tokenService.GenerateTokenHash(existingUser, token);

            // Save to the database to use later
            PasswordResetToken passwordResetToken = new()
            {
                AppUser = existingUser,
                TokenHash = tokenHash,
                ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(_configuration.GetValue<int>("PasswordResetToken:Minutes"))
            };
            TryValidateModel(passwordResetToken);
            if (!ModelState.IsValid)
            {
                _logger.LogError("Model state invalid: {@Detail}.", Utils.GetModelErrors(ModelState));
                return false;
            }

            _logger.LogDebug("Saving password reset token.");
            await _dbContext.PasswordResetTokens.AddAsync(passwordResetToken);
            await _dbContext.SaveChangesAsync();

            // Send the email
            _logger.LogInformation("Sending password reset token.");
            await _emailService.SendPasswordResetTokenEmail(existingUser, token);

            return true;
        }

        /// <summary>
        /// Checks if the username is taken by an existing or soft-deleted user.
        /// </summary>
        /// <param name="username"></param>
        /// <returns>True if username is taken and false otherwise.</returns>
        private async Task<bool> IsUsernameTaken(string username)
        {
            // Check if a user exists with the username
            AppUser? existingUser = await _dbContext.AppUsers.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Username == username.ToLower());
            return existingUser != null;
        }

        /// <summary>
        /// Checks if the email is taken by an existing or soft-deleted user.
        /// </summary>
        /// <param name="email"></param>
        /// <returns>True if email is taken and false otherwise.</returns>
        private async Task<bool> IsEmailTaken(string? email)
        {
            if (email == null) { return false; }

            // Check if a user exists with the email
            AppUser? existingUser = await _dbContext.AppUsers.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Email == email.ToLower() && x.IsEmailVerified);
            return existingUser != null;
        }

        /// <summary>
        /// Ends all of a user's sessions.  
        /// </summary>
        /// <param name="user"></param>
        private async Task EndSessionsOfUser(AppUser user)
        {
            List<UserSession> sessions = await _dbContext.UserSessions.Where(userSession => userSession.AppUser == user).ToListAsync();

            _logger.LogDebug("Deleting user sessions: {@UserSessions}.", sessions);
            _dbContext.UserSessions.RemoveRange(sessions);
            await _dbContext.SaveChangesAsync();
        }

        /// <summary>
        /// Starts the email verification process.
        /// Creates an email verification token and sends it out in an email if there is one to verify.
        /// </summary>
        /// <param name="user"></param>
        /// <returns></returns>
        private async Task StartEmailVerification(AppUser user)
        {
            // Throw error if no email to verify
            if (string.IsNullOrEmpty(user.Email)) { throw new InvalidOperationException("User has no email to verify."); }

            // Generate the email verification token and its hash
            string token = _tokenService.GenerateToken();
            string tokenHash = _tokenService.GenerateTokenHash(user, token);

            // Save token to the database to use later
            EmailVerificationToken emailVerificationToken = new()
            {
                AppUser = user,
                TokenHash = tokenHash,
                Email = user.Email,
                ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(_configuration.GetValue<int>("EmailVerificationToken:Minutes"))
            };
            TryValidateModel(emailVerificationToken);
            if (!ModelState.IsValid)
            {
                _logger.LogError("Model state invalid: {@Detail}.", Utils.GetModelErrors(ModelState));
                throw new Exception($"Model state invalid: {Utils.GetModelErrors(ModelState)}.");
            }
            await _dbContext.EmailVerificationTokens.AddAsync(emailVerificationToken);

            _logger.LogDebug("Saving email verification token.");
            await _dbContext.SaveChangesAsync();

            // Send the email
            _logger.LogInformation("Sending email verification token.");
            try
            {
                await _emailService.SendEmailVerificationTokenEmail(user, token);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Email failed to send.");
            }
        }
        #endregion
    }
}